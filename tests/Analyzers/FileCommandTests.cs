using DotOS.Abi;
using DotOS.ShellCommands;
using DotOS.FileSystemSubsystem;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.ShellSubsystem;
using DotOS.Tests.Analyzers.Block;
using DotOS.Tests.Analyzers.FileSystem;
using DotOS.Tests.TestFileSystem;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>The shell's commands for files (#174), through the FileSystem subsystem with the shell's own role, on two volumes in memory.</summary>
[Collection(BlockCollection.Name)]
public sealed class FileCommandTests
{
    private const string Other = "/Volumes/other";

    private readonly FileSystemHarness _files = new();
    private readonly FailingTree _system = new(2_000_000);
    private readonly FailingTree _other = new(150_000);
    private readonly List<string> _lines = [];
    private readonly FileCommands _commands;
    private readonly OpenedDirectory _admin;

    public FileCommandTests()
    {
        Assert.Equal(Status.Ok, SystemLayout.Make(_files.Mount(_system), _files.Time));
        _files.Mount(_other, "Volumes", "other");
        _admin = _files.Directory(ServiceRoles.Admin);
        _commands = new(_files.Directory(ServiceRoles.FileEditor), Fetch, Start, _lines.Add);
    }

    [Fact]
    public void ListsWhatIsThere()
    {
        Put("/Home/a file", new byte[1234]);
        Assert.Equal(["made /Home/sub"], Run("mkdir /Home/sub"));
        Assert.Equal(["2023-11-14 22:13:20 UTC           -  sub/", "2023-11-14 22:13:20 UTC        1234  a file"], Run("ls /Home").Order(StringComparer.Ordinal));
        Assert.Equal(["2023-11-14 22:13:20 UTC        1234  a file"], Run("ls \"/Home/a file\""));
        Assert.Equal(["Apps/", "Data/", "Home/", "Shared/", "System/", "Volumes/"], Run("ls").Select(line => line[(line.LastIndexOf(' ') + 1)..]).Order(StringComparer.Ordinal));
        Assert.EndsWith("  other/", Assert.Single(Run("ls /Volumes")));
        Assert.Equal(["there is no /nothing"], Run("ls /nothing"));
        Assert.Empty(Run("ls " + Other));
    }

    [Fact]
    public void ShowsTextAndNothingThatATerminalObeys()
    {
        Put("/Home/t", "one\r\n\ttwo\u001B[2J\u0007\u009B\n\nend"u8.ToArray());
        Assert.Equal(["one", "\ttwo?[2J???", "", "end"], Run("cat /Home/t"));
        Put("/Home/long", [.. Enumerable.Repeat((byte)'x', 5000)]);
        Assert.Equal(new string('x', 5000), string.Concat(Run("cat /Home/long")));
        Assert.True(_lines.Count > 1);
        Assert.Equal(["/Home is not the right kind: a file where a directory is needed, or the other way round"], Run("cat /Home"));
    }

    // As ApiNative and the program do it: the names are closed when that has ended.
    private void Start(string program, string text, OpenedDirectory names)
    {
        Func<CommandFiles, bool> run = program switch
        {
            "ls" => ListFiles.Run,
            "cat" => ShowFile.Run,
            "cp" => CopyFile.Run,
            "mv" => MoveFile.Run,
            "rm" => RemoveFile.Run,
            "mkdir" => DotOS.ShellCommands.MakeDirectory.Run,
            _ => AppendText.Run,
        };
        _handed?.Invoke(names);
        run(new CommandFiles(names, text, _lines.Add));
        names.Close();
    }

    private Action<OpenedDirectory>? _handed;

    /// <summary>What each command could do with what it is given, if it were not the program that it should be.</summary>
    [Fact]
    public void ACommandGetsWhatItsArgumentsNameAndNoMore()
    {
        Put("/Home/it", "text"u8.ToArray());
        Put("/Home/other", "other"u8.ToArray());
        Run("mkdir /Home/d");
        var tried = 0;
        void Try(string line, Action<OpenedDirectory> steps)
        {
            _handed = names =>
            {
                tried++;
                foreach (var beside in new[] { "", "/", "it", "/Home/it", "1/it", "1/../other", "3" })
                {
                    Assert.NotEqual(Status.Ok, names.OpenFile(beside, FileRights.Read, FileCreation.Never, out _));
                    Assert.NotEqual(Status.Ok, names.OpenDirectory(beside, FileRights.List, out _));
                    Assert.NotEqual(Status.Ok, names.Remove(beside));
                }

                ulong position = 0;
                Assert.NotEqual(Status.Ok, names.Next(ref position, out _));
                steps(names);
            };
            Run(line);
            _handed = null;
        }

        Try("ls /Home", names =>
        {
            Assert.Equal(Status.MissingRights, names.OpenDirectory("1", FileRights.Read, out _));
            Assert.Equal(Status.MissingRights, names.Remove("1"));
            Assert.Equal(Status.Ok, names.OpenDirectory("1", FileRights.List, out var directory));
            Assert.Equal(Status.MissingRights, directory.OpenFile("it", FileRights.Read, FileCreation.Never, out _));
            Assert.Equal(Status.MissingRights, directory.OpenDirectory("d", FileRights.List, out _));
            Assert.Equal(Status.MissingRights, directory.Stat("it", out _));
        });
        Try("cat /Home/it", names =>
        {
            Assert.Equal(Status.MissingRights, names.OpenFile("1", FileRights.Write, FileCreation.Never, out _));
            Assert.Equal(Status.MissingRights, names.MakeDirectory("1"));
        });
        Try("cat /Home", names => Assert.Equal(Status.WrongType, names.OpenDirectory("1", FileRights.Read, out _)));
        Try("cp /Home/it /Home/new", names =>
        {
            Assert.Equal(Status.MissingRights, names.Remove("1"));
            Assert.Equal(Status.MissingRights, names.Rename("1", "2"));
            Assert.Equal(Status.MissingRights, names.OpenFile("2", FileRights.Read, FileCreation.IfMissing, out _));
        });
        Try("rm /Home/other", names => Assert.Equal(Status.MissingRights, names.OpenFile("1", FileRights.Read, FileCreation.Never, out _)));
        Assert.Equal(5, tried);
        Assert.Equal("text"u8.ToArray(), Get("/Home/new"));
    }

    private string? _fetched;
    private readonly List<string> _started = [];

    // What the program does that the shell starts for it.
    private bool Fetch(string program, string arguments)
    {
        _started.Add(program + " " + arguments);
        if (_fetched == null)
            return false;
        if (arguments.EndsWith(" save", StringComparison.Ordinal))
        {
            _ = _admin.MakeDirectory("/Data/fetch");
            Put("/Data/fetch/fetched", System.Text.Encoding.ASCII.GetBytes(_fetched));
        }

        return true;
    }

    [Fact]
    public void WhatWasFetchedIsPutWhereItShouldBe()
    {
        Assert.Empty(Run("fetch https://example.org/a/b.txt /Home/b"));     // it has said why itself
        Assert.Equal(["fetch https://example.org/a/b.txt save"], _started);
        _fetched = "first";
        Assert.Empty(Run("fetch example.org"));
        Assert.Equal("fetch example.org", _started[^1]);
        Assert.Equal(["saved /Home/b"], Run("fetch https://example.org/a/b.txt /Home/b"));
        Assert.Equal(["first"], Run("cat /Home/b"));
        // Into a directory by the name that it has there, also on another volume.
        Assert.Equal(["saved /Home/b.txt"], Run("fetch https://example.org/a/b.txt?x=/y /Home"));
        Assert.Equal(["saved /Home/fetched"], Run("fetch https://example.org/ /Home"));
        Assert.Equal(["saved " + Other + "/b.txt"], Run("fetch https://example.org/a/b.txt " + Other));
        Assert.Equal(["first"], Run("cat " + Other + "/b.txt"));
        _fetched = "second";
        Assert.Equal(["/Home/b is there already"], Run("fetch https://example.org/a/b.txt /Home/b"));
        Assert.Equal(["first"], Run("cat /Home/b"));
        Assert.Equal(["there is no /Data/fetch/fetched"], Run("cat /Data/fetch/fetched"));
        Assert.StartsWith("/System/b may not be changed", Assert.Single(Run("fetch https://example.org/a/b.txt /System/b")));
        Assert.Equal(["an address has no spaces"], Run("fetch \"https://example.org/a b\" /Home/c"));
        Assert.StartsWith("usage: fetch", Assert.Single(Run("fetch")));
        Assert.StartsWith("usage: fetch", Assert.Single(Run("fetch a b c")));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65_536)]
    [InlineData(100_001)]
    public void CopiesAlsoToAnotherVolume(int length)
    {
        var bytes = new byte[length];
        new Random(length).NextBytes(bytes);
        Put("/Home/it", bytes);
        Assert.Equal(["copied /Home/it to /Home/copy"], Run("cp /Home/it /Home/copy"));
        Assert.Equal([$"copied /Home/it to {Other}/it"], Run("cp /Home/it " + Other));
        Assert.Equal(bytes, Get("/Home/copy"));
        Assert.Equal(bytes, Get(Other + "/it"));
        Assert.Equal(["/Home/copy is there already"], Run("cp /Home/it /Home/copy"));
        Assert.Equal(["/Home/it is there already"], Run("cp /Home/it /Home/it"));
        Assert.Equal(["/Home is a directory; only files are copied"], Run("cp /Home /Home/more"));
        Assert.Equal(["there is no /Home/none"], Run("cp /Home/none /Home/more"));
        Assert.Equal(bytes, Get("/Home/it"));
    }

    [Fact]
    public void ACopyThatDoesNotFitLeavesNothing()
    {
        Put("/Home/big", new byte[300_000]);
        Assert.Equal([$"the disk is full: {Other}/big"], Run("cp /Home/big " + Other));
        Assert.Equal([$"the disk is full: {Other}/big"], Run("mv /Home/big " + Other));
        Assert.Empty(Run("ls " + Other));
        Assert.Equal(300_000, Get("/Home/big").Length);
    }

    [Fact]
    public void MovesWithinAVolumeAndFilesBetweenTwo()
    {
        Put("/Home/it", "text"u8.ToArray());
        Run("mkdir /Home/d");
        Assert.Equal(["moved /Home/it to /Home/d/it"], Run("mv /Home/it /Home/d"));
        Assert.Equal(["moved /Home/d to /Home/e"], Run("mv /Home/d /Home/e"));
        Assert.Equal(["/Home/e is a directory; only files are moved to another volume"], Run("mv /Home/e " + Other));
        Assert.Equal([$"moved /Home/e/it to {Other}/new"], Run($"mv /Home/e/it {Other}/new"));
        Assert.Equal("text"u8.ToArray(), Get(Other + "/new"));
        Assert.Empty(Run("ls /Home/e"));
        Assert.Equal(["there is no /Home/e/it"], Run("mv /Home/e/it /Home/x"));
        Assert.Equal(["there is no /Home/none/x"], Run("mv /Home/e /Home/none/x"));
        Assert.StartsWith("/Home/e cannot be used", Assert.Single(Run("mv /Home/e /Home/e/f")));
    }

    /// <summary>The old file goes only once the new one is on its disk.</summary>
    [Fact]
    public void AMoveWhoseCopyIsNotFlushedKeepsTheFile()
    {
        Put("/Home/it", "text"u8.ToArray());
        _other.FlushStatus = Status.DeviceError;
        Assert.Equal([$"{Other}/it failed: status 15"], Run("mv /Home/it " + Other));
        Assert.Equal("text"u8.ToArray(), Get("/Home/it"));
        Assert.Empty(Run("ls " + Other));
    }

    [Fact]
    public void RemovesAndAppends()
    {
        Assert.Equal(["appended to /Home/a b"], Run("append \"/Home/a b\"   first  line "));
        Assert.Equal(["appended to /Home/a b"], Run("append \"/Home/a b\" \"second\""));
        Assert.Equal("first  line\n\"second\"\n"u8.ToArray(), Get("/Home/a b"));
        Assert.Equal(["only ASCII text can be appended"], Run("append /Home/x \u20AC"));
        Assert.Equal(["/Home is not empty"], Run("rm /Home"));
        Assert.Equal(["removed /Home/a b"], Run("rm \"/Home/a b\""));
        Assert.Equal(["there is no /Home/a b"], Run("rm \"/Home/a b\""));
        Assert.Equal(["removed /Home/"], Run("rm /Home/"));
    }

    [Fact]
    public void AChangeThatIsNotOnTheDiskIsNotCalledDone()
    {
        _other.FlushStatus = Status.DeviceError;
        Assert.Equal([$"{Other}/d failed: status 15"], Run($"mkdir {Other}/d"));
        // The other volume's trouble is none of this one's.
        Assert.Equal(["made /Home/d"], Run("mkdir /Home/d"));
    }

    [Fact]
    public void WhatIsTheSystemsStays()
    {
        Put("/System/Config/it", "text"u8.ToArray());
        Put("/Home/mine", "mine"u8.ToArray());
        Assert.Equal(["text"], Run("cat /System/Config/it"));
        Assert.Equal(["copied /System/Config/it to /Home/it"], Run("cp /System/Config/it /Home"));
        foreach (var command in new[]
        {
            "rm /System/Config/it", "rm /Apps", "mv /System /Home/s", "mv /System/Config/it /Home/moved", $"mv /System/Config/it {Other}", "cp /Home/mine /Apps", "cp /Home/mine /System/new",
            "mv /Home/mine /Apps/mine", "mkdir /Apps/new", "append /System/Config/it more", "append /Apps/new text",
        })
        {
            Assert.Contains("may not be changed", Run(command)[0]);
        }

        Assert.Equal("text"u8.ToArray(), Get("/System/Config/it"));
        Assert.Equal("mine"u8.ToArray(), Get("/Home/mine"));
        Assert.Empty(Run("ls /Apps"));
        Assert.Empty(Run("ls " + Other));
    }

    [Theory]
    [InlineData("cat")]
    [InlineData("cat a b")]
    [InlineData("ls a b")]
    [InlineData("cp a")]
    [InlineData("cp a b c")]
    [InlineData("mv \"a b")]
    [InlineData("rm \"\"")]
    [InlineData("append a")]
    public void AWrongLineOnlySaysHow(string line) => Assert.StartsWith("usage: " + line.Split(' ')[0], Assert.Single(Run(line)));

    [Fact]
    public void OtherCommandsAreNotTaken()
    {
        foreach (var line in new[] { "", "lsx", "help", "\"ls" })
            Assert.False(_commands.Run(line));
        Assert.Empty(_lines);
    }

    /// <summary>Every command, with each of the driver's calls failing in turn: no file stays open and no memory is lost.</summary>
    [Fact]
    public void NoFailureLeavesAnythingOpen()
    {
        Put("/Home/it", new byte[70_000]);
        var before = PageBuffer.Live;
        foreach (var command in new[] { "ls /Home", "cat /Home/it", "cp /Home/it /Home/copy", "mv /Home/it /Home/moved", "mkdir /Home/d", "append /Home/it text", "rm /Home/it" })
        {
            for (var failing = 1; failing < 60; failing++)
            {
                _system.FailingCall = failing;
                Run(command);
                _system.FailingCall = 0;
                Assert.NotEmpty(_lines);
                Assert.Equal(0, _files.Sessions.Count);
                Assert.Equal(before, PageBuffer.Live);
                foreach (var name in new[] { "copy", "moved", "d" })
                    _admin.Remove("/Home/" + name);
                if (_admin.Stat("/Home/it", out _) != Status.Ok)
                    Put("/Home/it", new byte[70_000]);
            }
        }
    }

    private List<string> Run(string line)
    {
        _lines.Clear();
        _commands.Run(line);
        return [.. _lines];
    }

    private void Put(string path, byte[] bytes)
    {
        Assert.Equal(Status.Ok, _admin.OpenFile(path, FileRights.Write, FileCreation.Always, out var file));
        Assert.Equal(Status.Ok, file.Write(bytes));
        file.Close();
    }

    private byte[] Get(string path)
    {
        Assert.Equal(Status.Ok, _admin.OpenFile(path, FileRights.Read, FileCreation.Never, out var file));
        Assert.Equal(Status.Ok, file.Length(out var length));
        var bytes = new byte[length];
        Assert.Equal((Status.Ok, bytes.Length), (file.Read(bytes, out var read), read));
        file.Close();
        return bytes;
    }

    private sealed class FailingTree(ulong capacity) : MemoryTree(capacity)
    {
        private int _calls;

        public Status FlushStatus { get; set; } = Status.Ok;

        /// <summary>Which call from now on fails; 0 for none.</summary>
        public int FailingCall
        {
            get;
            set
            {
                field = value;
                _calls = 0;
            }
        }

        public override Status Lookup(ulong directory, string name, out ulong node)
        {
            node = 0;
            return Fails() ? Status.DeviceError : base.Lookup(directory, name, out node);
        }

        public override Status Create(ulong directory, string name, bool isDirectory, ulong time, out ulong node)
        {
            node = 0;
            return Fails() ? Status.DeviceError : base.Create(directory, name, isDirectory, time, out node);
        }

        public override Status Read(ulong node, ulong offset, uint count, MemoryObject buffer, out MemoryObject filled, out uint read)
        {
            read = 0;
            filled = buffer;
            return Fails() ? Status.DeviceError : base.Read(node, offset, count, buffer, out filled, out read);
        }

        public override Status Write(ulong node, ulong offset, uint count, MemoryObject buffer, ulong time, out MemoryObject returned, out ulong writtenAt)
        {
            writtenAt = 0;
            returned = buffer;
            return Fails() ? Status.DeviceError : base.Write(node, offset, count, buffer, time, out returned, out writtenAt);
        }

        public override Status Remove(ulong directory, string name) => Fails() ? Status.DeviceError : base.Remove(directory, name);

        public override Status Rename(ulong directory, string name, ulong newDirectory, string newName) => Fails() ? Status.DeviceError : base.Rename(directory, name, newDirectory, newName);

        public override Status Flush() => Fails() ? Status.DeviceError : FlushStatus;

        private bool Fails() => FailingCall != 0 && ++_calls == FailingCall;
    }
}
