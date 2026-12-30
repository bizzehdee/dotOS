using DotOS.Abi;
using DotOS.FilesSubsystem;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Sdk.Testing;
using DotOS.Tests.Analyzers.Block;
using DotOS.Tests.Analyzers.FileSystem;
using DotOS.Tests.Analyzers.Gui;
using DotOS.Tests.TestFileSystem;
using Xunit;

namespace DotOS.Tests.Analyzers.Files;

/// <summary>Files (#99) over the real FileSystem with the role that Init gives it: what is copied, moved and removed, that nothing is lost when that fails, and the window.</summary>
[Collection(BlockCollection.Name)]
public sealed class FilesTests : IDisposable
{
    private readonly HostApi _app = HostApi.Start("files");
    private readonly FileSystemHarness _files = new();
    private readonly GuiWindowTests.Screen _screen = new();
    private readonly MemoryTree _stick = new(300_000);
    private readonly OpenedDirectory _admin;
    private readonly FileWork _work;
    private FilesWindow? _window;

    public FilesTests()
    {
        _files.Mount(new MemoryTree(1_000_000));
        _files.Mount(_stick, "Volumes", "stick");
        _admin = _files.Directory(ServiceRoles.Admin);
        foreach (var path in new[] { "/System", "/Apps", "/Data", "/Home", "/Home/letters", "/Home/letters/old", "/Home/other" })
            Assert.Equal(Status.Ok, _admin.MakeDirectory(path));
        Put("/System/x", "system");
        Put("/Home/a.txt", "a");
        Put("/Home/letters/b.txt", new string('b', 100_000));
        Put("/Home/letters/old/c.txt", "c");
        _work = new FileWork(_files.Directory(ServiceRoles.FileEditor));
    }

    public void Dispose()
    {
        _window?.Close();
        _app.Dispose();
    }

    [Fact]
    public void AFolderIsCopiedWithAllThatIsInIt()
    {
        Assert.Equal("Copied letters.", _work.Copy("/Home/letters", "/Volumes/stick/letters", false));
        Assert.Equal(Tree("/Home/letters").Select(path => path.Replace("/Home/", "/Volumes/stick/")), Tree("/Volumes/stick/letters"));
        // Into itself: what is copied is what was there before.
        var before = Tree("/Home/letters");
        Assert.Equal("Copied copy.", _work.Copy("/Home/letters", "/Home/letters/old/copy", false));
        Assert.Equal(before.Select(path => path.Replace("/Home/letters/", "/Home/letters/old/copy/")), Tree("/Home/letters/old/copy"));
        Assert.Equal("There is a.txt already.", _work.Copy("/Home/letters/old/c.txt", "/Home/a.txt", false));
        Assert.Equal("a", Content("/Home/a.txt"));
        Assert.Equal("nothing is not there any more.", _work.Copy("/Home/nothing", "/Home/new", false));
        Assert.DoesNotContain(Tree("/"), path => path.Contains(".copying", StringComparison.Ordinal));
    }

    [Fact]
    public void WhatIsReplacedStaysUntilTheOtherIsThere()
    {
        Put("/Volumes/stick/a.txt", "old");
        Assert.Equal("Copied a.txt.", _work.Copy("/Home/a.txt", "/Volumes/stick/a.txt", true));
        Assert.Equal("a", Content("/Volumes/stick/a.txt"));

        Put("/Volumes/stick/a.txt", new string('o', 250_000));
        var before = Tree("/Volumes/stick");
        Assert.Equal("The disk is full.", _work.Copy("/Home/letters/b.txt", "/Volumes/stick/a.txt", true));
        Assert.Equal("The disk is full.", _work.Move("/Home/letters", "/Volumes/stick/letters", false));
        Assert.Equal(before, Tree("/Volumes/stick"));
        Assert.Equal(100_000, Content("/Home/letters/b.txt").Length);

        Assert.Equal("Moved a.txt.", _work.Move("/Home/letters/old/c.txt", "/Home/a.txt", true));
        Assert.Equal("c", Content("/Home/a.txt"));
        Assert.Equal(["/Home/letters/", "/Home/letters/b.txt 100000", "/Home/letters/old/"], Tree("/Home/letters"));
    }

    [Fact]
    public void MovingBetweenDisksRemovesTheFirstOnlyAfterwards()
    {
        var before = Tree("/Home/letters");
        Assert.Equal("Moved moved.", _work.Move("/Home/letters", "/Volumes/stick/moved", false));
        Assert.Equal(before.Select(path => path.Replace("/Home/letters", "/Volumes/stick/moved")), Tree("/Volumes/stick/moved"));
        Assert.Equal(Status.NotFound, _admin.Stat("/Home/letters", out _));

        // From a disk that can only be read there are two of them then.
        _stick.IsReadOnly = true;
        Assert.StartsWith("back was copied, but not all of it was removed", _work.Move("/Volumes/stick/moved", "/Home/back", false));
        Assert.Equal(Tree("/Volumes/stick/moved").Length, Tree("/Home/back").Length);
        Assert.Equal("a.txt may not be changed: it is the system's, or its disk can only be read.", _work.Copy("/Home/a.txt", "/Volumes/stick/a.txt", false));
    }

    [Fact]
    public void AFolderIsNotMovedIntoItself()
    {
        var before = Tree("/Home");
        Assert.NotEqual("Moved letters.", _work.Move("/Home/letters", "/Home/letters/old/letters", false));
        Assert.Equal(before, Tree("/Home"));
    }

    [Fact]
    public void WhatIsStoppedLeavesNothing()
    {
        var before = Tree("/");
        _work.Stop();
        Assert.Equal("Stopped. Nothing was changed.", _work.Copy("/Home/letters", "/Home/new", false));
        Assert.Equal("Stopped. Some of it is removed.", _work.Remove("/Home/letters"));
        Assert.Equal(before, Tree("/"));
        _work.Reset();
        Assert.Equal("Removed letters.", _work.Remove("/Home/letters"));
        Assert.Equal(Status.NotFound, _admin.Stat("/Home/letters", out _));
        Assert.StartsWith("x may not be changed", _work.Remove("/System/x"));
        Assert.StartsWith("a.txt may not be changed", _work.Copy("/Home/a.txt", "/Apps/a.txt", false));
        Assert.Equal("system", Content("/System/x"));
    }

    [Theory]
    [InlineData("/", "", "/")]
    [InlineData("/Home", "Home", "/")]
    [InlineData("/Home/a b/", "a b", "/Home")]
    [InlineData("/Volumes//Stick/x", "x", "/Volumes//Stick")]
    public void PathsHaveNamesAndDirectories(string path, string name, string directory) =>
        Assert.Equal((name, directory), (Subsystems.FilePath.NameIn(path), Subsystems.FilePath.DirectoryOf(path)));

    [Fact]
    public void ThePersonGoesThroughFoldersAndChangesThem()
    {
        Open();
        Assert.Equal(("/Home", "Folder"), (Window.Directory, Window.Details.Split(',')[0]));
        // letters/, other/, a.txt
        Press(KeyCode.Down, KeyCode.Down);
        Assert.StartsWith("1 bytes", Window.Details);
        Press(KeyCode.Enter);
        Assert.StartsWith("Open it from an app", Window.Message);
        Control(KeyCode.C);
        Press(KeyCode.Home, KeyCode.Enter);
        Assert.Equal("/Home/letters", Window.Directory);
        Control(KeyCode.V);
        Finish();
        Assert.Equal("Copied a.txt.", Window.Message);
        Assert.Equal("a", Content("/Home/letters/a.txt"));

        // Again: there is one now. Then where it came from, which makes another by itself.
        Control(KeyCode.V);
        Press(KeyCode.Enter);
        Finish();
        Assert.Equal("Copied a (2).txt.", Window.Message);
        Press(KeyCode.Backspace);
        Assert.Equal("/Home", Window.Directory);
        Control(KeyCode.V);
        Finish();
        Assert.Contains("/Home/a (2).txt 1", Tree("/Home"));

        // A new folder is chosen, so it is what is renamed and removed.
        Control(KeyCode.N);
        Type("new");
        Press(KeyCode.Enter);
        Assert.Equal("Made new.", Window.Message);
        Control(KeyCode.R);
        Type("a/b");
        Press(KeyCode.Enter);
        Assert.Equal("a/b is not a name for this disk.", Window.Message);
        Press(KeyCode.Home, KeyCode.Down);
        Control(KeyCode.R);
        Type("newer");
        Press(KeyCode.Enter);
        Assert.Equal("It is called newer now.", Window.Message);
        Press(KeyCode.Delete, KeyCode.Enter);       // Keep it has the keys
        Press(KeyCode.Delete, KeyCode.Escape);
        Assert.False(Window.IsBusy);
        Press(KeyCode.Delete, KeyCode.Tab, KeyCode.Enter);
        Finish();
        Assert.Equal("Removed newer.", Window.Message);

        // Up to the top, whose folders stay, and to the disks.
        Control(KeyCode.U);
        Assert.Equal("/", Window.Directory);
        Press(KeyCode.Delete);
        Assert.Equal("Home is needed by the system.", Window.Message);
        Control(KeyCode.L);
        Control(KeyCode.X);
        Assert.Equal(("/Volumes", "stick is a disk."), (Window.Directory, Window.Message));
    }

    [Fact]
    public void WhatIsCutIsPastedOnceAndAFileCanBeReplaced()
    {
        Put("/Home/letters/a.txt", "older");
        Open();
        Press(KeyCode.End);
        Control(KeyCode.X);
        Control(KeyCode.V);                         // where it is
        Assert.False(Window.IsBusy);
        Press(KeyCode.Home, KeyCode.Enter);
        Control(KeyCode.V);
        Press(KeyCode.Tab, KeyCode.Enter);
        Control(KeyCode.V);
        Assert.Equal("One thing at a time.", Window.Message);
        Finish();
        Assert.Equal(("a", Status.NotFound), (Content("/Home/letters/a.txt"), _admin.Stat("/Home/a.txt", out _)));
        Control(KeyCode.V);
        Assert.Equal("Cut or copy something first.", Window.Message);

        // The folder goes while it is looked at.
        Assert.Equal("Removed letters.", _work.Remove("/Home/letters"));
        Control(KeyCode.E);
        Assert.Equal("/Home", Window.Directory);
    }

    private FilesWindow Window => _window!;

    private void Open()
    {
        // Not before Finish, or it could be over before a test has looked.
        _app.HoldsBackgroundWork = true;
        _app.GrantScreen(HostIpc.Serve(new AppDisplayDispatcher(_screen)));
        Assert.Equal(Status.Ok, TrueTypeFont.Read(FontTests.SystemFont("sans.ttf"), out var sans));
        Assert.Equal(Status.Ok, FilesWindow.Open(_files.Directory(ServiceRoles.FileEditor), _work, Theme.Light(sans.At(14), sans.At(14)), out _window));
    }

    // What was begun is brought to its end beside this.
    private void Finish()
    {
        Assert.True(Window.IsBusy);
        _app.HoldsBackgroundWork = false;
        Assert.True(SpinWait.SpinUntil(
            () =>
            {
                _app.RunEvents();
                return !Window.IsBusy;
            },
            10_000));
        _app.HoldsBackgroundWork = true;
    }

    private void Press(params KeyCode[] codes)
    {
        foreach (var code in codes)
            _screen.Tell(WindowEventKind.KeyDown, code: code);
        _app.RunEvents();
    }

    private void Control(KeyCode code)
    {
        _screen.Tell(WindowEventKind.KeyDown, code: code, modifiers: Modifiers.Control);
        _app.RunEvents();
    }

    private void Type(string text)
    {
        foreach (var letter in text)
            _screen.Tell(WindowEventKind.KeyDown, character: letter);
        _app.RunEvents();
    }

    private void Put(string path, string text)
    {
        Assert.Equal(Status.Ok, _admin.OpenFile(path, FileRights.Write, FileCreation.IfMissing, out var file));
        Assert.Equal(Status.Ok, file.SetLength(0));
        Assert.Equal(Status.Ok, file.Write(System.Text.Encoding.UTF8.GetBytes(text)));
        file.Close();
    }

    private string Content(string path)
    {
        Assert.Equal(Status.Ok, _admin.OpenFile(path, FileRights.Read, FileCreation.Never, out var file));
        var bytes = new byte[300_000];
        Assert.Equal(Status.Ok, file.Read(bytes, out var count));
        file.Close();
        return System.Text.Encoding.UTF8.GetString(bytes, 0, count);
    }

    // Each path below, a folder with a / at its end and a file with its length.
    private string[] Tree(string path)
    {
        Assert.Equal(Status.Ok, _admin.Stat(path, out var top));
        if (!top.IsDirectory)
            return [$"{path} {top.Length}"];
        List<string> all = [path.TrimEnd('/') + "/"];
        Assert.Equal(Status.Ok, _admin.OpenDirectory(path, FileRights.Read, out var directory));
        for (var position = 0UL; directory.Next(ref position, out var entry) == Status.Ok;)
            all.AddRange(Tree(path.TrimEnd('/') + "/" + entry.Name));
        directory.Close();
        return [.. all.Order(StringComparer.Ordinal)];
    }
}
