using DotOS.Abi;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Sdk.Testing;
using DotOS.Tests.Analyzers.Block;
using DotOS.Tests.Analyzers.FileSystem;
using DotOS.Tests.Analyzers.Gui;
using DotOS.Tests.TestFileSystem;
using DotOS.TextEditor;
using Xunit;

namespace DotOS.Tests.Analyzers.TextEditor;

/// <summary>The editor (#99) over the real FileSystem and at a display that the test plays: what is opened and saved, and that nothing typed is lost without a question.</summary>
[Collection(BlockCollection.Name)]
public sealed class EditorTests : IDisposable
{
    private readonly HostApi _app = HostApi.Start("text-editor");
    private readonly FileSystemHarness _files = new();
    private readonly GuiWindowTests.Screen _screen = new();
    private readonly OpenedDirectory _admin;
    private readonly GuiWindow _window;
    private readonly Editor _editor;

    public EditorTests()
    {
        _files.Mount(new MemoryTree(3 << 20));
        _admin = _files.Directory(ServiceRoles.Admin);
        _app.GrantWindows(HostIpc.Serve(new AppDisplayDispatcher(_screen)));
        Assert.Equal(Status.Ok, TrueTypeFont.Read(FontTests.SystemFont("sans.ttf"), out var sans));
        Assert.Equal(Status.Ok, GuiWindow.Open("editor", 400, 300, out _window, Theme.Light(sans.At(14), sans.At(14))));
        _editor = new Editor(_window);
        Assert.Equal(Status.Ok, _window.Step(1));
    }

    public void Dispose()
    {
        _editor.End();
        _window.End();
        _app.Dispose();
    }

    [Fact]
    public void ATextIsWrittenSavedAndOpenedAgain()
    {
        Type("one");
        Assert.Equal("*Untitled - Text Editor", _screen.Title);
        WillPick("/a.txt", FileCreation.IfMissing);
        Press(KeyCode.S);
        Assert.Equal((PickKind.Save, "text.txt"), _app.AskedFor);
        Assert.Equal(("a.txt - Text Editor", "one"), (_screen.Title, Content("/a.txt")));

        // From now on it is that file, without a question.
        Type("2");
        Press(KeyCode.S);
        Assert.Equal("one2", Content("/a.txt"));

        Put("/b.txt", "\uFEFFlonger text\r\nof two lines\r\n");
        WillPick("/b.txt", FileCreation.Never);
        Press(KeyCode.O);
        Assert.Equal((PickKind.Change, ""), _app.AskedFor);
        Assert.Equal("b.txt - Text Editor", _screen.Title);
        Press(KeyCode.A);
        Type("x");
        Tell(KeyCode.Enter);
        Press(KeyCode.S);
        Assert.Equal(("\uFEFFx\r\n", "one2"), (Content("/b.txt"), Content("/a.txt")));

        Press(KeyCode.N);
        Assert.Equal("Untitled - Text Editor", _screen.Title);
        Type("new");
        Press(KeyCode.S);                           // the person picks none
        Assert.Equal(("*Untitled - Text Editor", "\uFEFFx\r\n"), (_screen.Title, Content("/b.txt")));
    }

    [Fact]
    public void NothingTypedIsLostWithoutAQuestion()
    {
        Type("one");
        Close();
        Close();                                    // asked once only
        Tell(KeyCode.Escape);
        Assert.Equal((false, false), (_window.IsClosed, _window.Surface.HasOverlay));

        // Saved by the question, but none was picked: it stays.
        Close();
        Tell(KeyCode.Enter);
        Assert.False(_window.IsClosed);
        Put("/b.txt", "other");
        WillPick("/b.txt", FileCreation.Never);
        Press(KeyCode.O);
        Assert.True(_window.Surface.HasOverlay);
        Tell(KeyCode.Tab);
        Tell(KeyCode.Enter);
        Assert.Equal("b.txt - Text Editor", _screen.Title);

        Type("x");
        Close();
        Tell(KeyCode.Enter);
        Assert.Equal((true, "xother"), (_window.IsClosed, Content("/b.txt")));
    }

    [Fact]
    public void WhatCannotBeOpenedLeavesTheTextThatIsThere()
    {
        Type("one");
        WillPick("/a.txt", FileCreation.IfMissing);
        Press(KeyCode.S);
        Assert.Equal(Status.Ok, _admin.OpenFile("/bytes", FileRights.Write, FileCreation.Always, out var made));
        Assert.Equal(Status.Ok, made.Write([0x41, 0xFF, 0x42]));
        made.Close();
        Put("/large", new string('x', Editor.MaxBytes + 1));
        foreach (var path in new[] { "/bytes", "/large" })
        {
            WillPick(path, FileCreation.Never);
            Press(KeyCode.O);
            Assert.Equal("a.txt - Text Editor", _screen.Title);
        }

        Type("2");
        Press(KeyCode.S);
        Assert.Equal("one2", Content("/a.txt"));
    }

    /// <summary>The room for all of it is taken first, so that what is on the disk is not half overwritten.</summary>
    [Fact]
    public void AFullDiskLeavesTheFileAsItWas()
    {
        Put("/a.txt", "before");
        WillPick("/a.txt", FileCreation.Never);
        Press(KeyCode.O);
        Type(new string('y', 9000));
        Put("/one", new string('x', 1 << 20));
        Put("/two", new string('x', 1 << 20));
        Put("/three", new string('x', (1 << 20) - 4096));
        Press(KeyCode.S);
        Assert.Equal(("*a.txt - Text Editor", "before"), (_screen.Title, Content("/a.txt")));
        Assert.Equal(Status.Ok, _admin.Remove("/one"));
        Press(KeyCode.S);
        Assert.Equal(("a.txt - Text Editor", 9006), (_screen.Title, Content("/a.txt").Length));
    }

    private void WillPick(string path, FileCreation creation)
    {
        Assert.Equal(Status.Ok, _admin.OpenFile(path, FileRights.Read | FileRights.Write, creation, out var file));
        _app.WillPick(file.Session, path[1..]);
    }

    private void Put(string path, string text)
    {
        Assert.Equal(Status.Ok, _admin.OpenFile(path, FileRights.Write, FileCreation.Always, out var file));
        Assert.Equal(Status.Ok, file.Write(System.Text.Encoding.UTF8.GetBytes(text)));
        file.Close();
    }

    private string Content(string path)
    {
        Assert.Equal(Status.Ok, _admin.OpenFile(path, FileRights.Read, FileCreation.Never, out var file));
        var bytes = new byte[1 << 20];
        Assert.Equal(Status.Ok, file.Read(bytes, out var count));
        file.Close();
        return System.Text.Encoding.UTF8.GetString(bytes, 0, count);
    }

    private void Type(string text)
    {
        foreach (var letter in text)
            _screen.Tell(WindowEventKind.KeyDown, character: letter);
        _window.Step(1);
    }

    private void Tell(KeyCode code)
    {
        _screen.Tell(WindowEventKind.KeyDown, code: code);
        _window.Step(1);
    }

    private void Press(KeyCode code)
    {
        _screen.Tell(WindowEventKind.KeyDown, code: code, modifiers: Modifiers.Control);
        _window.Step(1);
        _window.Step(1);                            // for what was picked
    }

    private void Close()
    {
        _screen.Tell(WindowEventKind.CloseWanted);
        _window.Step(1);
    }
}
