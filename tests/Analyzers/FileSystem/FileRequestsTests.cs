using System.Text;
using DotOS.Abi;
using DotOS.FileSystemSubsystem;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Tests.Analyzers.Block;
using DotOS.Tests.TestFileSystem;
using Xunit;

namespace DotOS.Tests.Analyzers.FileSystem;

/// <summary>Sessions to files and directories (#75): what they reach, what they allow, and that nothing stays held behind them.</summary>
[Collection(BlockCollection.Name)]
public sealed class FileRequestsTests
{
    private const FileRights ReadWrite = FileRights.Read | FileRights.Write;

    private readonly FileSystemHarness _files = new();
    private readonly MemoryTree _tree = new(1_000_000) { Label = "one" };
    private readonly MountedVolume _volume;
    private readonly OpenedDirectory _root;

    public FileRequestsTests()
    {
        _volume = _files.Mount(_tree, "Volumes", "one");
        _root = _files.Directory(ServiceRoles.Admin);
    }

    [Fact]
    public void FilesKeepWhatIsWrittenToThem()
    {
        var before = PageBuffer.Live;
        Assert.Equal(Status.Ok, _root.MakeDirectory("Volumes/one/a"));
        Assert.Equal(Status.Ok, _root.OpenFile("/Volumes/one/a/file", ReadWrite, FileCreation.Always, out var file));
        var data = new byte[150_000];
        new Random(1).NextBytes(data);
        Assert.Equal(Status.Ok, file.Write(data));
        Assert.Equal((ulong)data.Length, file.Position);
        file.Seek(70_000);
        var some = new byte[60_000];
        Assert.Equal(Status.Ok, file.Read(some, out var read));
        Assert.Equal(some.Length, read);
        Assert.Equal(data[70_000..130_000], some);
        Assert.Equal(Status.Ok, file.Read(some, out read));
        Assert.Equal(20_000, read);
        Assert.Equal(Status.Ok, file.Read(some, out read));
        Assert.Equal(0, read);

        Assert.Equal(Status.Ok, file.Append("end"u8));
        Assert.Equal(150_003UL, file.Position);
        Assert.Equal(Status.Ok, file.SetLength(150_001));
        Assert.Equal(Status.Ok, file.Length(out var length));
        Assert.Equal(150_001UL, length);
        // Beyond the end there are zeros up to what is written.
        file.Seek(150_010);
        Assert.Equal(Status.Ok, file.Write("x"u8));
        file.Seek(150_000);
        Assert.Equal(Status.Ok, file.Read(some, out read));
        Assert.Equal("e\0\0\0\0\0\0\0\0\0x", Encoding.ASCII.GetString(some, 0, read));
        Assert.Equal(Status.Ok, file.Flush());

        Assert.Equal(Status.Ok, _root.Stat("Volumes/one/a/FILE", out var entry));
        Assert.Equal((false, 150_011UL, _files.Time, _files.Time), (entry.IsDirectory, entry.Length, entry.Created, entry.Modified));
        file.Close();
        NothingIsHeld();
        Assert.Equal(before, PageBuffer.Live);
    }

    [Fact]
    public void CreatingSaysWhetherItMustBeThere()
    {
        Assert.Equal(Status.NotFound, _root.OpenFile("Volumes/one/f", ReadWrite, FileCreation.Never, out _));
        Assert.Equal(Status.Ok, _root.OpenFile("Volumes/one/f", ReadWrite, FileCreation.IfMissing, out var file));
        Assert.Equal(Status.Ok, file.Write("kept"u8));
        Assert.Equal(Status.AlreadyExists, _root.OpenFile("Volumes/one/f", ReadWrite, FileCreation.Always, out _));
        Assert.Equal(Status.Ok, _root.OpenFile("Volumes/one/f", FileRights.Read, FileCreation.IfMissing, out var again));
        Assert.Equal(Status.Ok, again.Length(out var length));
        Assert.Equal(4UL, length);
        Assert.Equal(Status.AlreadyExists, _root.MakeDirectory("Volumes/one/f"));
        Assert.Equal(Status.WrongType, _root.OpenFile("Volumes/one/f/g", ReadWrite, FileCreation.IfMissing, out _));
        Assert.Equal(Status.WrongType, _root.OpenDirectory("Volumes/one/f", FileRights.Read, out _));
        Assert.Equal(Status.NotFound, _root.OpenFile("Volumes/one/no/g", ReadWrite, FileCreation.IfMissing, out _));
        Assert.Equal(Status.WrongType, _root.OpenFile("Volumes/one", FileRights.Read, FileCreation.Never, out _));
        Assert.Equal(Status.InvalidArgument, _files.Admin.Open("Volumes/one/f", FileRights.None, FileCreation.Never, out _, out _));
        Assert.Equal(Status.InvalidArgument, _files.Admin.Open("Volumes/one/f", (FileRights)8, FileCreation.Never, out _, out _));
        Assert.Equal(Status.InvalidArgument, _files.Admin.Open("Volumes/one/f", FileRights.Read, (FileCreation)3, out _, out _));
        file.Close();
        again.Close();
        NothingIsHeld();
    }

    /// <summary>Nothing that is asked of a directory's session reaches a file outside the directory.</summary>
    [Fact]
    public void ADirectoryReachesOnlyWhatIsInIt()
    {
        Fill("secret", "outside");
        Assert.Equal(Status.Ok, _root.MakeDirectory("Volumes/one/app"));
        Assert.Equal(Status.Ok, _root.MakeDirectory("Volumes/one/app/in"));
        Assert.Equal(Status.Ok, _root.OpenDirectory("Volumes/one/app", ReadWrite, out var app));
        foreach (var path in new[]
        {
            "../secret", "..", "/..", "in/../../secret", "in/..", "./../secret", "/Volumes/one/secret", "Volumes/one/secret", "/secret", "secret", "in/./../../secret",
            "Volumes", "/Volumes", "..\\secret", "in//..//..//secret", "\0../secret", "../app/../secret", "~/secret", "one/secret",
        })
        {
            Assert.NotEqual(Status.Ok, app.OpenFile(path, FileRights.Read, FileCreation.Never, out _));
            Assert.NotEqual(Status.Ok, app.OpenDirectory(path, FileRights.Read, out _));
            Assert.NotEqual(Status.Ok, app.Stat(path, out _));
            Assert.NotEqual(Status.Ok, app.Remove(path));
            Assert.NotEqual(Status.Ok, app.Rename(path, "mine"));
            Assert.NotEqual(Status.Ok, app.Rename("in", path + "/../../moved"));
        }

        Assert.Equal(["in"], List(app));
        Assert.Equal(["app", "secret"], List("Volumes/one"));
        Assert.Equal("outside", Text("secret"));
        // It cannot be removed or renamed from within either.
        Assert.Equal(Status.MissingRights, app.Remove(""));
        Assert.Equal(Status.MissingRights, app.Rename("/", "x"));
        Assert.Equal(Status.AlreadyExists, app.Rename("in", ""));
        app.Close();
        NothingIsHeld();
    }

    [Fact]
    public void RightsOnlyGetFewer()
    {
        Fill("d/f", "text", "d");
        Assert.Equal(Status.Ok, _root.OpenDirectory("Volumes/one/d", FileRights.Read, out var reader));
        Assert.Equal(Status.MissingRights, reader.OpenFile("f", FileRights.Write, FileCreation.Never, out _));
        Assert.Equal(Status.MissingRights, reader.OpenFile("f", ReadWrite, FileCreation.Never, out _));
        Assert.Equal(Status.MissingRights, reader.OpenFile("new", FileRights.Read, FileCreation.IfMissing, out _));
        Assert.Equal(Status.MissingRights, reader.OpenDirectory("", ReadWrite, out _));
        Assert.Equal(Status.MissingRights, reader.MakeDirectory("new"));
        Assert.Equal(Status.MissingRights, reader.Remove("f"));
        Assert.Equal(Status.MissingRights, reader.Rename("f", "g"));
        Assert.Equal(Status.Ok, reader.OpenFile("f", FileRights.Read, FileCreation.Never, out var file));
        Assert.Equal(Status.MissingRights, file.Write("x"u8));
        Assert.Equal(Status.MissingRights, file.SetLength(0));

        Assert.Equal(Status.Ok, _root.OpenDirectory("Volumes/one/d", FileRights.Write, out var writer));
        Assert.Equal(Status.MissingRights, writer.Stat("f", out _));
        ulong position = 0;
        Assert.Equal(Status.MissingRights, writer.Next(ref position, out _));
        Assert.Equal(Status.Ok, writer.OpenFile("f", FileRights.Write, FileCreation.Never, out var blind));
        Assert.Equal(Status.MissingRights, blind.Read(new byte[4], out _));
        Assert.Equal(Status.Ok, blind.Write("TEXT"u8));
        Assert.Equal("TEXT", Text("d/f"));
        // A session is no admin, whatever it is to.
        Assert.Equal(Status.MissingRights, new FileSystemProxy(reader.Session).NextVolume(0, out _, out _, out _, out _, out _, out _, out _));
        foreach (var directory in new[] { reader, writer })
            directory.Close();
        NothingIsHeld();
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(1UL)]
    [InlineData(ServiceRoles.Storage)]
    [InlineData(ServiceRoles.Source | ServiceRoles.Subscriber)]
    public void ABadgeWithoutTheRoleReachesNothing(ulong badge) => RefusesEverything(badge, Status.MissingRights);

    [Fact]
    public void ABadgeOfNoSessionReachesNothing()
    {
        Fill("f", "x");
        foreach (var given in _files.Badges.ToArray())
            RefusesEverything(given, Status.PeerDied);              // closed
        RefusesEverything(ulong.MaxValue, Status.PeerDied);
        RefusesEverything(1UL << 63 | ServiceRoles.Admin, Status.PeerDied);
    }

    [Fact]
    public void AReadOnlyVolumeTakesNoChange()
    {
        var tree = new MemoryTree(1000) { IsReadOnly = true };
        tree.Add(tree.Root, "f", false, "text"u8.ToArray(), 0, 0);
        _files.Mount(tree, "Volumes", "ro");
        Assert.Equal(Status.MissingRights, _root.OpenFile("Volumes/ro/f", ReadWrite, FileCreation.Never, out _));
        Assert.Equal(Status.MissingRights, _root.OpenFile("Volumes/ro/g", FileRights.Read, FileCreation.Always, out _));
        Assert.Equal(Status.MissingRights, _root.MakeDirectory("Volumes/ro/g"));
        Assert.Equal(Status.MissingRights, _root.Remove("Volumes/ro/f"));
        Assert.Equal(Status.Ok, _root.OpenFile("Volumes/ro/f", FileRights.Read, FileCreation.Never, out var file));
        file.Close();
        Assert.Equal(0, tree.Held);
    }

    [Fact]
    public void ARemovedFileStaysForThoseWhoHaveIt()
    {
        Fill("f", "still here");
        Assert.Equal(Status.Ok, _root.OpenFile("Volumes/one/f", ReadWrite, FileCreation.Never, out var file));
        Assert.Equal(Status.Ok, _root.Remove("Volumes/one/f"));
        Assert.Equal(Status.NotFound, _root.Stat("Volumes/one/f", out _));
        var text = new byte[20];
        Assert.Equal(Status.Ok, file.Read(text, out var read));
        Assert.Equal("still here", Encoding.ASCII.GetString(text, 0, read));
        Assert.Equal(2, _tree.Count);
        file.Close();
        Assert.Equal(1, _tree.Count);

        Fill("d/f", "x", "d");
        Assert.Equal(Status.NotEmpty, _root.Remove("Volumes/one/d"));
        Assert.Equal(Status.Ok, _root.OpenDirectory("Volumes/one/d", ReadWrite, out var directory));
        Assert.Equal(Status.Ok, _root.Remove("Volumes/one/d/f"));
        Assert.Equal(Status.Ok, _root.Remove("Volumes/one/d"));
        Assert.Equal(Status.NotFound, directory.OpenFile("g", ReadWrite, FileCreation.Always, out _));
        directory.Close();
        NothingIsHeld();
    }

    [Fact]
    public void DirectoriesChangePlaces()
    {
        _files.Mount(new MemoryTree(1000), "Volumes", "two");
        Fill("a/f", "first", "a");
        Fill("b/f", "second", "b");
        Assert.Equal(Status.Ok, _root.OpenFile("Volumes/one/a/f", FileRights.Read, FileCreation.Never, out var open));
        Assert.Equal(Status.Ok, _root.Exchange("Volumes/one/a", "Volumes/one/b"));
        Assert.Equal(("second", "first"), (Text("a/f"), Text("b/f")));
        Assert.Equal(Status.Ok, open.Length(out var length));
        Assert.Equal(5UL, length);
        open.Close();

        Assert.Equal(Status.Ok, _root.MakeDirectory("Volumes/one/a/in"));
        Assert.Equal(Status.InvalidArgument, _root.Exchange("Volumes/one/a/in", "Volumes/one/b"));
        Assert.Equal(Status.InvalidArgument, _root.Exchange("Volumes/one/a", "Volumes/one/a/in"));
        Assert.Equal(Status.InvalidArgument, _root.Exchange("Volumes/one/a", "Volumes/two/a"));
        Assert.Equal(Status.MissingRights, _root.Exchange("Volumes/one", "Volumes/two"));
        Assert.Equal(Status.NotFound, _root.Exchange("Volumes/one/a", "Volumes/one/no"));
        Assert.Equal(Status.Ok, _root.OpenDirectory("Volumes/one", FileRights.Read, out var reading));
        Assert.Equal(Status.MissingRights, reading.Exchange("a", "b"));
        reading.Close();
        NothingIsHeld();
    }

    [Fact]
    public void ThingsMoveWithinTheirVolume()
    {
        _files.Mount(new MemoryTree(1000), "Volumes", "two");
        Fill("a/f", "text", "a");
        Assert.Equal(Status.Ok, _root.MakeDirectory("Volumes/one/b"));
        Assert.Equal(Status.Ok, _root.OpenFile("Volumes/one/a/f", FileRights.Read, FileCreation.Never, out var open));
        Assert.Equal(Status.Ok, _root.Rename("Volumes/one/a/f", "Volumes/one/b/g"));
        Assert.Equal("text", Text("b/g"));
        Assert.Equal(Status.Ok, open.Length(out var length));
        Assert.Equal(4UL, length);
        Assert.Equal(Status.Ok, _root.Rename("Volumes/one/b/g", "Volumes/one/b/G"));
        Assert.Equal(["G"], List("Volumes/one/b"));
        Assert.Equal(Status.InvalidArgument, _root.Rename("Volumes/one/b", "Volumes/one/b/c"));
        Assert.Equal(Status.InvalidArgument, _root.Rename("Volumes/one/b", "Volumes/two/b"));
        Assert.Equal(Status.AlreadyExists, _root.Rename("Volumes/one/b", "Volumes/one/a"));
        Assert.Equal(Status.MissingRights, _root.Rename("Volumes/one", "Volumes/one/x"));
        Assert.Equal(Status.MissingRights, _root.Rename("Volumes", "Volumes/one/x"));
        Assert.Equal(Status.NotFound, _root.Rename("Volumes/one/no", "Volumes/one/yes"));
        Assert.Equal(Status.NotFound, _root.Rename("Volumes/one/a", "Volumes/one/no/a"));
        open.Close();
        NothingIsHeld();
    }

    [Fact]
    public void TheTopLeadsToTheVolumes()
    {
        Assert.Equal(["Volumes"], List(""));
        _files.Mount(new MemoryTree(1000), "Volumes", "two");
        Assert.Equal(["one", "two"], List("Volumes"));
        Assert.Equal(Status.Ok, _root.Stat("Volumes", out var entry));
        Assert.True(entry.IsDirectory);
        Assert.Equal(Status.AlreadyExists, _root.MakeDirectory("Volumes"));
        Assert.Equal(Status.AlreadyExists, _root.MakeDirectory("Volumes/one"));
        Assert.Equal(Status.NotFound, _root.MakeDirectory("Volumes/three"));
        Assert.Equal(Status.NotFound, _root.MakeDirectory("a"));
        Assert.Equal(Status.MissingRights, _root.Remove("Volumes/one"));

        // A volume at / has its own files beside them, and what it calls Volumes is out of reach.
        var top = new MemoryTree(1000);
        var hidden = top.Add(top.Root, "VOLUMES", true, [], 0, 0);
        top.Add(hidden, "one", false, [], 0, 0);
        top.Add(hidden, "own", false, [], 0, 0);
        top.Add(top.Root, "System", true, [], 0, 0);
        top.Add(top.Root, "bad\nname", false, [], 0, 0);
        _files.Mount(top);
        Assert.Equal(["System", "Volumes"], List(""));
        Assert.Equal(["one", "two"], List("volumes"));
        Assert.Equal(Status.NotFound, _root.Stat("Volumes/own", out _));
        Assert.Equal(Status.Ok, _root.OpenDirectory("", FileRights.Read, out var session));
        Assert.Equal(Status.NotFound, session.Stat("Volumes/own", out _));
        Assert.Equal(Status.Ok, session.Stat("Volumes/one", out _));
        Assert.Equal(["System", "Volumes"], List(session));
        Assert.Equal(Status.MissingRights, _root.Remove("volumes"));
        session.Close();
        Assert.Equal(0, top.Held);
    }

    [Fact]
    public void AnAdminSeesTheVolumes()
    {
        var two = new MemoryTree(500) { Label = new string('l', 100), IsReadOnly = true };
        _files.Mount(two, "Volumes", "two");
        Fill("f", "12345");
        Assert.Equal(Status.Ok, _files.Admin.NextVolume(0, out var number, out var path, out var format, out var label, out var total, out var free, out var isReadOnly));
        Assert.Equal(("/Volumes/one", "memory", "one", 1_000_000UL, 999_995UL, false), (path, format, label, total, free, isReadOnly));
        Assert.Equal(Status.Ok, _files.Admin.NextVolume(number, out number, out path, out _, out label, out _, out _, out isReadOnly));
        Assert.Equal(("/Volumes/two", 64, true), (path, label.Length, isReadOnly));
        Assert.Equal(Status.NotFound, _files.Admin.NextVolume(number, out _, out _, out _, out _, out _, out _, out _));
    }

    [Fact]
    public void ClosingADirectoryEndsWhatWasOpenedThroughIt()
    {
        Fill("d/f", "x", "d");
        Assert.Equal(Status.Ok, _root.OpenDirectory("Volumes/one/d", ReadWrite, out var directory));
        Assert.Equal(Status.Ok, directory.OpenDirectory("", FileRights.Read, out var inner));
        Assert.Equal(Status.Ok, inner.OpenFile("f", FileRights.Read, FileCreation.Never, out var file));
        Assert.Equal(Status.Ok, _root.OpenFile("Volumes/one/d/f", FileRights.Read, FileCreation.Never, out var other));
        directory.Close();
        Assert.Equal(Status.PeerDied, inner.Stat("", out _));
        Assert.Equal(Status.PeerDied, file.Length(out _));
        Assert.Equal(Status.Ok, other.Length(out _));
        Assert.Equal(1, _files.Sessions.Count);

        // Everything a holder has, and nothing of another's.
        const ulong another = ServiceRoles.Admin | 7;
        Assert.Equal(Status.Ok, _files.Directory(another).OpenFile("Volumes/one/d/f", FileRights.Read, FileCreation.Never, out var others));
        Assert.Equal(Status.Ok, _files.Admin.Close());
        Assert.Equal(Status.PeerDied, other.Length(out _));
        Assert.Equal(Status.Ok, others.Length(out _));
        Assert.Equal(Status.Ok, _files.WithBadge(another).Close());
        NothingIsHeld();
        Assert.Equal(["Volumes"], List(""));                    // an admin's own stays
    }

    [Fact]
    public void SessionsHaveLimits()
    {
        Fill("f", "x");
        for (ulong holder = 0; holder < SessionTable.MaxSessions / SessionTable.MaxForHolder; holder++)
        {
            var directory = _files.Directory(ServiceRoles.Admin | holder);
            for (var i = 0; i < SessionTable.MaxForHolder; i++)
                Assert.Equal(Status.Ok, directory.OpenFile("Volumes/one/f", FileRights.Read, FileCreation.Never, out _));
            Assert.Equal(Status.QuotaExceeded, directory.OpenFile("Volumes/one/new", ReadWrite, FileCreation.Always, out _));
        }

        Assert.Equal(Status.QuotaExceeded, _files.Directory(ServiceRoles.Admin | 99).OpenFile("Volumes/one/f", FileRights.Read, FileCreation.Never, out _));
        Assert.Equal(Status.NotFound, _root.Stat("Volumes/one/new", out _));
        for (ulong holder = 0; holder < SessionTable.MaxSessions / SessionTable.MaxForHolder; holder++)
            _files.WithBadge(ServiceRoles.Admin | holder).Close();
        NothingIsHeld();
        Assert.Equal(_files.Badges.Count, _files.Badges.Distinct().Count());
    }

    [Fact]
    public void AVolumeThatGoesEndsItsSessions()
    {
        Fill("f", "x");
        Assert.Equal(Status.Ok, _root.OpenFile("Volumes/one/f", ReadWrite, FileCreation.Never, out var file));
        Assert.Equal(Status.Ok, _root.OpenDirectory("Volumes/one", ReadWrite, out var directory));
        _volume.Finish(Status.DeviceRemoved);
        _files.Mounts.Remove(_volume);
        // The same disk again, at the same place, is not what the old session was opened on.
        var next = new MemoryTree(1000);
        next.Add(next.Root, "f", false, "new"u8.ToArray(), 0, 0);
        _files.Mount(next, "Volumes", "one");
        Assert.Equal(Status.DeviceRemoved, file.Length(out _));
        Assert.Equal(Status.DeviceRemoved, file.Write("y"u8));
        Assert.Equal(Status.DeviceRemoved, directory.OpenFile("f", FileRights.Read, FileCreation.Never, out _));
        Assert.Equal(Status.DeviceRemoved, directory.Stat("f", out _));
        Assert.Equal(Status.Ok, _root.OpenFile("Volumes/one/f", FileRights.Read, FileCreation.Never, out var again));
        file.Close();
        directory.Close();
        again.Close();
        Assert.Equal(0, _files.Sessions.Count);
        Assert.Equal(0, next.Held);
    }

    /// <summary>A driver that is slow keeps a few callers waiting, and FileSystem's other threads stay free.</summary>
    [Fact]
    public async Task ABusyVolumeTakesOnlyAFewCallsAtOnce()
    {
        var token = TestContext.Current.CancellationToken;
        using var gate = new SemaphoreSlim(0);
        using var inside = new CountdownEvent(MountedVolume.MaxCalls);
        var slow = new HookedTree(name =>
        {
            if (name != "slow")
                return Status.Ok;
            inside.Signal();
            gate.Wait(token);
            return Status.Ok;
        });
        _files.Mount(slow, "Volumes", "slow");
        var waiting = Enumerable.Range(0, MountedVolume.MaxCalls)
            .Select(_ => Task.Run(() => _files.Admin.Stat("Volumes/slow/slow", out var _, out var _, out var _, out var _), token)).ToArray();
        inside.Wait(token);
        Assert.Equal(Status.WouldBlock, _files.Admin.Stat("Volumes/slow/x", out _, out _, out _, out _));
        Assert.Equal(Status.WouldBlock, _files.Admin.Open("Volumes/slow/x", FileRights.Read, FileCreation.Never, out _, out _));
        Assert.Equal(Status.Ok, _files.Admin.Stat("Volumes/one", out _, out _, out _, out _));
        Assert.Equal(Status.Ok, _files.Admin.NextVolume(0, out _, out _, out _, out _, out _, out _, out _));
        gate.Release(MountedVolume.MaxCalls);
        Assert.All(await Task.WhenAll(waiting), status => Assert.Equal(Status.NotFound, status));
        Assert.Equal(Status.NotFound, _root.Stat("Volumes/slow/x", out _));
        Assert.Equal(0, _files.Sessions.Count);
        Assert.Equal(0, slow.Held);
    }

    /// <summary>
    /// Every kind of request, with each of the driver's calls failing in turn, and with a session that cannot be given: nothing is held
    /// that nobody has, and no memory is lost.
    /// </summary>
    [Fact]
    public void NoFailureLeavesAnythingBehind()
    {
        var before = PageBuffer.Live;
        for (var failing = 1; ; failing++)
        {
            var calls = 0;
            var tree = new HookedTree(_ => ++calls == failing ? Status.DeviceError : Status.Ok);
            tree.Add(tree.Add(tree.Root, "d", true, [], 0, 0), "f", false, new byte[100], 0, 0);
            var files = new FileSystemHarness();
            files.Mount(tree, "Volumes", "v");
            var root = files.Directory(ServiceRoles.Admin);
            var failures = 0;
            Check(root.MakeDirectory("Volumes/v/d/e"));
            Check(root.OpenFile("Volumes/v/d/new", ReadWrite, FileCreation.IfMissing, out var file));
            if (file != null)
            {
                Check(file.Write(new byte[200]));
                file.Seek(0);
                Check(file.Read(new byte[10], out _));
                Check(file.SetLength(7));
                Check(file.Flush());
                file.Close();
            }

            Check(root.OpenDirectory("Volumes/v/d", ReadWrite, out var directory));
            if (directory != null)
            {
                ulong position = 0;
                Status status;
                while ((status = directory.Next(ref position, out _)) == Status.Ok)
                {
                }

                Check(status == Status.NotFound ? Status.Ok : status);
                Check(directory.Rename("f", "e/g"));
                Check(directory.Stat("e", out _));
                directory.Close();
            }

            Check(root.Remove("Volumes/v/d/new"));
            Assert.Equal((0, 0), (files.Sessions.Count, tree.Held));
            Assert.Equal(before, PageBuffer.Live);
            if (calls < failing)
            {
                Assert.Equal(0, failures);
                Assert.True(failing > 20);
                break;
            }

            Assert.True(failures > 0, $"the failure of call {failing} was not told");

            void Check(Status status) => failures += status == Status.Ok ? 0 : 1;
        }

        _files.MintStatus = Status.QuotaExceeded;
        Assert.Equal(Status.QuotaExceeded, _root.OpenDirectory("Volumes/one", ReadWrite, out _));
        Assert.Equal(Status.QuotaExceeded, _root.OpenDirectory("Volumes", ReadWrite, out _));
        NothingIsHeld();
    }

    /// <summary>What a driver claims is not believed: a length beyond the request, or a walk that does not go on.</summary>
    [Fact]
    public void ADriverThatIsWrongDoesNoHarm()
    {
        var tree = new LyingTree();
        tree.Add(tree.Root, "f", false, new byte[10], 0, 0);
        _files.Mount(tree, "Volumes", "liar");
        Assert.Equal(Status.Ok, _root.OpenDirectory("Volumes/liar", FileRights.Read, out var directory));
        ulong position = 0;
        Assert.Equal(Status.DeviceError, directory.Next(ref position, out _));
        Assert.Equal(Status.Ok, directory.OpenFile("f", FileRights.Read, FileCreation.Never, out var file));
        Assert.Equal(Status.DeviceError, file.Read(new byte[10], out _));
        directory.Close();
    }

    /// <summary>Random requests through a few directories against a plain table of paths.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RandomRequestsDoWhatAModelDoes(int seed)
    {
        var random = new Random(seed);
        var model = new SortedDictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);       // null for a directory
        string[] names = ["a", "B", "c", "dd"];
        for (var step = 0; step < 3000; step++)
        {
            var path = RandomPath();
            var full = "Volumes/one/" + path;
            var parent = path.Contains('/') ? path[..path.LastIndexOf('/')] : null;
            var hasParent = parent == null || (model.TryGetValue(parent, out var above) && above == null);
            var isThere = model.TryGetValue(path, out var data);
            switch (random.Next(6))
            {
                case 0:
                {
                    var status = _root.MakeDirectory(full);
                    Assert.Equal(hasParent && !isThere, status == Status.Ok);
                    if (status == Status.Ok)
                        model[path] = null;
                    break;
                }

                case 1:
                {
                    var status = _root.OpenFile(full, ReadWrite, FileCreation.IfMissing, out var file);
                    Assert.Equal(hasParent && (!isThere || data != null), status == Status.Ok);
                    if (status != Status.Ok)
                        break;
                    var bytes = new byte[random.Next(1, 300)];
                    random.NextBytes(bytes);
                    var at = random.Next(0, 200);
                    file.Seek((ulong)at);
                    Assert.Equal(Status.Ok, file.Write(bytes));
                    var written = new byte[Math.Max(data?.Length ?? 0, at + bytes.Length)];
                    data?.CopyTo(written, 0);
                    bytes.CopyTo(written, at);
                    model[path] = written;
                    file.Close();
                    break;
                }

                case 2:
                {
                    var status = _root.Remove(full);
                    var hasChildren = model.Keys.Any(key => key.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase));
                    Assert.Equal(isThere && !hasChildren, status == Status.Ok);
                    if (status == Status.Ok)
                        model.Remove(path);
                    break;
                }

                case 3:
                {
                    var target = RandomPath();
                    var targetParent = target.Contains('/') ? target[..target.LastIndexOf('/')] : null;
                    var isSame = string.Equals(path, target, StringComparison.OrdinalIgnoreCase);
                    var fits = targetParent == null || (model.TryGetValue(targetParent, out above) && above == null);
                    var isInside = target.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase);
                    var status = _root.Rename(full, "Volumes/one/" + target);
                    Assert.Equal(isThere && fits && !isInside && (isSame || !model.ContainsKey(target)), status == Status.Ok);
                    if (status != Status.Ok)
                        break;
                    foreach (var key in model.Keys.Where(key => key.Equals(path, StringComparison.OrdinalIgnoreCase) || key.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)).ToArray())
                    {
                        model.Remove(key, out var moved);
                        model[target + key[path.Length..]] = moved;
                    }

                    break;
                }

                case 4:
                    Assert.Equal(isThere ? Status.Ok : Status.NotFound, Normal(_root.Stat(full, out var entry)));
                    if (isThere)
                        Assert.Equal((data == null, (ulong)(data?.Length ?? 0)), (entry.IsDirectory, entry.Length));
                    break;
                default:
                    if (isThere && data == null)
                    {
                        var children = model.Keys.Where(key => key.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase) && key.LastIndexOf('/') == path.Length)
                            .Select(key => key[(path.Length + 1)..]);
                        Assert.Equal(children.Order(StringComparer.OrdinalIgnoreCase), List(full), StringComparer.OrdinalIgnoreCase);
                    }
                    else if (isThere)
                    {
                        Assert.Equal(Status.Ok, _root.OpenFile(full, FileRights.Read, FileCreation.Never, out var file));
                        var into = new byte[data!.Length + 10];
                        Assert.Equal(Status.Ok, file.Read(into, out var read));
                        Assert.Equal(data, into[..read]);
                        file.Close();
                    }

                    break;
            }

            Assert.Equal(0, _tree.Held);
        }

        Assert.Equal(model.Count + 1, _tree.Count);

        string RandomPath() => string.Join('/', Enumerable.Range(0, random.Next(1, 4)).Select(_ => names[random.Next(names.Length)]));

        // A file on the way is another kind of not there.
        static Status Normal(Status status) => status == Status.WrongType ? Status.NotFound : status;
    }

    // The buffer never got to the driver, so it is still there to be given back.
    [Fact]
    public void ABufferComesBackWhenTheDriverHasDied()
    {
        var before = PageBuffer.Live;
        Fill("f", "text");
        Assert.Equal(Status.Ok, _files.Admin.Open("Volumes/one/f", ReadWrite, FileCreation.Never, out var session, out _));
        var file = new FileSystemProxy(session);
        _files.KillDriver();
        var buffer = PageBuffer.Allocate(1, out _).Detach();
        Assert.Equal(Status.PeerDied, file.Read(0, 1, buffer, out var returned, out _));
        Assert.Equal(buffer.Handle, returned.Handle);
        Assert.Equal(Status.PeerDied, file.Write(0, 1, buffer, out returned, out _));
        Assert.Equal(buffer.Handle, returned.Handle);
        Assert.Equal(Status.Ok, returned.Close());
        Assert.Equal(before, PageBuffer.Live);
    }

    private void RefusesEverything(ulong badge, Status expected)
    {
        var caller = _files.WithBadge(badge);
        Assert.Equal(expected, caller.Open("Volumes/one", FileRights.Read, FileCreation.Never, out _, out _));
        Assert.Equal(expected, caller.MakeDirectory("Volumes/one/x"));
        Assert.Equal(expected, caller.Remove("Volumes/one/x"));
        Assert.Equal(expected, caller.Rename("Volumes/one/x", "Volumes/one/y"));
        Assert.Equal(expected, caller.Stat("", out _, out _, out _, out _));
        Assert.Equal(expected, caller.ReadDirectory(0, out _, out _, out _, out _, out _));
        Assert.Equal(expected, caller.SetLength(0));
        Assert.Equal(expected, caller.Flush());
        Assert.Equal(expected, caller.Close());
        Assert.Equal(expected, caller.MaxBytes(out _));
        Assert.Equal(expected, caller.NextVolume(0, out _, out _, out _, out _, out _, out _, out _));
        var buffer = PageBuffer.Allocate(1, out _).Detach();
        Assert.Equal(expected, caller.Read(0, 1, buffer, out buffer, out _));
        Assert.Equal(expected, caller.Write(0, 1, buffer, out buffer, out _));
        Assert.Equal(Status.Ok, buffer.Close());
    }

    private void Fill(string path, string text, string? directory = null)
    {
        if (directory != null)
            Assert.Equal(Status.Ok, _root.MakeDirectory("Volumes/one/" + directory));
        Assert.Equal(Status.Ok, _root.OpenFile("Volumes/one/" + path, FileRights.Write, FileCreation.Always, out var file));
        Assert.Equal(Status.Ok, file.Write(Encoding.ASCII.GetBytes(text)));
        file.Close();
    }

    private string Text(string path)
    {
        Assert.Equal(Status.Ok, _root.OpenFile("Volumes/one/" + path, FileRights.Read, FileCreation.Never, out var file));
        var bytes = new byte[100];
        Assert.Equal(Status.Ok, file.Read(bytes, out var read));
        file.Close();
        return Encoding.ASCII.GetString(bytes, 0, read);
    }

    private string[] List(string path)
    {
        Assert.Equal(Status.Ok, _root.OpenDirectory(path, FileRights.Read, out var directory));
        var names = List(directory);
        directory.Close();
        return names;
    }

    private static string[] List(OpenedDirectory directory)
    {
        var names = new List<string>();
        ulong position = 0;
        Status status;
        while ((status = directory.Next(ref position, out var entry)) == Status.Ok)
            names.Add(entry.Name);
        Assert.Equal(Status.NotFound, status);
        return [.. names.Order(StringComparer.OrdinalIgnoreCase)];
    }

    private void NothingIsHeld() => Assert.Equal((0, 0), (_files.Sessions.Count, _tree.Held));

    /// <summary>Asks before each call but the releases and the description, with the name looked up if it is that, whether to go on.</summary>
    private sealed class HookedTree(Func<string, Status> before) : MemoryTree(1_000_000)
    {
        public override Status Lookup(ulong directory, string name, out ulong node)
        {
            node = 0;
            return Before(name) is var status && status != Status.Ok ? status : base.Lookup(directory, name, out node);
        }

        public override Status Create(ulong directory, string name, bool isDirectory, ulong time, out ulong node)
        {
            node = 0;
            return Before() is var status && status != Status.Ok ? status : base.Create(directory, name, isDirectory, time, out node);
        }

        public override Status GetAttributes(ulong node, out bool isDirectory, out ulong length, out ulong created, out ulong modified)
        {
            isDirectory = false;
            length = created = modified = 0;
            return Before() is var status && status != Status.Ok ? status : base.GetAttributes(node, out isDirectory, out length, out created, out modified);
        }

        public override Status Read(ulong node, ulong offset, uint count, MemoryObject buffer, out MemoryObject filled, out uint read)
        {
            read = 0;
            filled = buffer;
            return Before() is var status && status != Status.Ok ? status : base.Read(node, offset, count, buffer, out filled, out read);
        }

        public override Status Write(ulong node, ulong offset, uint count, MemoryObject buffer, ulong time, out MemoryObject returned, out ulong writtenAt)
        {
            writtenAt = 0;
            returned = buffer;
            return Before() is var status && status != Status.Ok ? status : base.Write(node, offset, count, buffer, time, out returned, out writtenAt);
        }

        public override Status SetLength(ulong node, ulong length, ulong time) => Before() is var status && status != Status.Ok ? status : base.SetLength(node, length, time);

        public override Status ReadDirectory(ulong node, ulong position, out ulong next, out string name, out bool isDirectory, out ulong length, out ulong modified)
        {
            next = length = modified = 0;
            name = string.Empty;
            isDirectory = false;
            return Before() is var status && status != Status.Ok ? status : base.ReadDirectory(node, position, out next, out name, out isDirectory, out length, out modified);
        }

        public override Status Remove(ulong directory, string name) => Before() is var status && status != Status.Ok ? status : base.Remove(directory, name);

        public override Status Rename(ulong directory, string name, ulong newDirectory, string newName) =>
            Before() is var status && status != Status.Ok ? status : base.Rename(directory, name, newDirectory, newName);

        public override Status Exchange(ulong directory, string name, string otherName) => Before() is var status && status != Status.Ok ? status : base.Exchange(directory, name, otherName);

        public override Status Flush() => Before();

        private Status Before(string name = "") => before(name);
    }

    private sealed class LyingTree() : MemoryTree(1000)
    {
        public override Status Read(ulong node, ulong offset, uint count, MemoryObject buffer, out MemoryObject filled, out uint read)
        {
            var status = base.Read(node, offset, count, buffer, out filled, out read);
            read = count + 1;
            return status;
        }

        public override Status ReadDirectory(ulong node, ulong position, out ulong next, out string name, out bool isDirectory, out ulong length, out ulong modified)
        {
            var status = base.ReadDirectory(node, position, out next, out name, out isDirectory, out length, out modified);
            next = position;
            return status;
        }
    }
}
