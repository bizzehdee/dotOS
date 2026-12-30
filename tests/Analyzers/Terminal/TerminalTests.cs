using DotOS.Abi;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Sdk.Testing;
using DotOS.TerminalSubsystem;
using Xunit;

namespace DotOS.Tests.Analyzers.Terminal;

/// <summary>Terminal (#99): what it shows, and who reads what is typed. Every character is 8 by 16 pixels here.</summary>
public sealed class TerminalTests
{
    private const int Columns = 10;
    private const int Rows = 4;
    private readonly Theme _theme;
    private readonly TerminalConsole _console;
    private readonly TerminalView _view;
    private readonly Surface _surface;
    private readonly ConsoleProxy _shell;
    private readonly ConsoleProxy _app;
    private readonly ConsoleProxy _apiNative;
    private int _changes;

    public TerminalTests()
    {
        byte[] file = [0x36, 0x04, 0, 16, .. Enumerable.Range(0, 256 * 16).Select(i => (byte)(i / 16 <= ' ' ? 0 : 0x1C))];
        Assert.Equal(Status.Ok, BitmapFont.Read(file, out var font));
        _theme = Theme.Dark(font, font);
        _console = new TerminalConsole(() => _changes++);
        _view = new TerminalView(_console, Columns, Rows);
        var size = TerminalView.SizeOf(_theme, Columns, Rows);
        _surface = new Surface(_theme, size.Width, size.Height) { Content = _view };
        _surface.Focus(_view);
        Paint();
        var endpoint = HostIpc.Serve(new ConsoleDispatcher(_console), IConsole.ShellBadge);
        _shell = new ConsoleProxy(endpoint);
        _app = new ConsoleProxy(HostIpc.WithBadge(endpoint, 1UL << 32));
        _apiNative = new ConsoleProxy(HostIpc.WithBadge(endpoint, IConsole.ApiNativeBadge));
    }

    [Theory]
    [InlineData("one\ntwo", "one|two")]
    [InlineData("a\tb", "a       b")]
    [InlineData("abc\b \b\bx", "ax ")]
    [InlineData("old\rn", "nld")]
    [InlineData("\u001b[7mred\u001b[0m \u001b[1;31mx\u001b=y", "red xy")]
    [InlineData("a\u0007\u007f\u0085b\u00e9", "ab\u00e9")]
    [InlineData("\b\n", "|")]
    public void OnlyTextIsShown(string written, string expected)
    {
        var text = new TerminalText();
        text.Write(written);
        Assert.Equal(expected.Replace('|', '\n'), All(text));
    }

    [Fact]
    public void TheOldestLinesAreForgotten()
    {
        var text = new TerminalText();
        for (var i = 0; i < TerminalText.MaxLines + 10; i++)
            text.Write(i + "\n");
        Assert.Equal((11, TerminalText.MaxLines + 10), (text.First, text.Last));
        Assert.Equal("11", text.Line(11).ToString());
        Assert.Equal("11\n12\n1", text.Between(default, new TextPlace(13, 1)));

        // Few but long ones, too; and one without an end is broken.
        text.Write(new string('x', 3 * TerminalText.MaxCharacters));
        Assert.InRange(text.Last - text.First, 1, TerminalText.MaxCharacters / TerminalText.MaxLine);
        Assert.Equal(TerminalText.MaxLine, text.Line(text.First).Length);
    }

    [Fact]
    public void WhatIsTypedIsShownAndReadByTheShell()
    {
        var session = Open(_shell);
        Assert.Equal(Status.WouldBlock, _shell.Read(session, out _));
        Type("hex");
        Press(KeyCode.Backspace);
        Press(KeyCode.Tab);
        Type("lp");
        Assert.Equal(Status.WouldBlock, _shell.Read(session, out _));
        Press(KeyCode.Enter);
        Assert.Equal(Status.Ok, _shell.Read(session, out var line));
        Assert.Equal("help", line);
        Assert.Equal("help\n", All(_console.Text));
        Assert.Equal(1, _changes);

        // A shell that was started again has one session, not two.
        var next = Open(_shell);
        Assert.Equal(Status.InvalidArgument, _shell.Read(session, out _));
        Assert.Equal(Status.WouldBlock, _shell.Read(next, out _));
    }

    [Fact]
    public void AnAppThatWasStartedThereReadsUntilItEnds()
    {
        var shell = Open(_shell);
        var app = Open(_app);
        Type("a");
        Press(KeyCode.Enter);
        Assert.Equal(Status.InvalidArgument, _shell.Read(app, out _));
        Assert.Equal(Status.WouldBlock, _shell.Read(shell, out _));
        Assert.Equal(Status.Ok, _app.Read(app, out var line));
        Assert.Equal("a", line);

        // Only ApiNative ends it.
        Assert.Equal(Status.MissingRights, _shell.EndApp(1UL << 32));
        Assert.Equal(Status.Ok, _apiNative.EndApp(1UL << 32));
        Assert.Equal(Status.InvalidArgument, _app.Read(app, out _));
        Type("b");
        Press(KeyCode.Enter);
        Assert.Equal(Status.Ok, _shell.Read(shell, out line));
        Assert.Equal("b", line);

        // One that ended without a word: the line is for the shell.
        var ready = Notification.Create(out _);
        Assert.Equal(Status.Ok, _app.Open(ready.ForSignalling(out _), out _));
        ready.Close();
        Type("c");
        Press(KeyCode.Enter);
        Assert.Equal(Status.Ok, _shell.Read(shell, out line));
        Assert.Equal("c", line);
    }

    [Fact]
    public void WhatIsConsolesAloneIsRefused()
    {
        Assert.Equal(Status.MissingRights, _shell.Prompt("?", out _));
        Assert.Equal(Status.MissingRights, _shell.Ask("?", out _));
        Assert.Equal(Status.MissingRights, _shell.Type('y'));
        Assert.Equal(Status.MissingRights, _shell.HasScreen(out _));
        Assert.Equal(Status.MissingRights, _shell.Answer(1, PromptAnswer.Yes));
        Assert.Equal(string.Empty, All(_console.Text));
    }

    [Fact]
    public void TheWindowIsToldOnceUntilItLooks()
    {
        _shell.Write("a");
        _app.Write("b");
        Assert.Equal(1, _changes);
        _view.ShowNew();
        _shell.Write("c");
        Assert.Equal(2, _changes);
    }

    [Fact]
    public void ALongLineIsBrokenAndTheEndIsSeen()
    {
        _shell.Write("0123456789abc\n");
        _view.ShowNew();
        var pixels = Paint();
        Assert.True(Ink(pixels, 0, 9));
        Assert.True(Ink(pixels, 1, 2));
        Assert.False(Ink(pixels, 1, 3));

        // Two more rows than there are: the first two are gone.
        _shell.Write("x\n\nz");
        _view.ShowNew();
        pixels = Paint();
        Assert.Equal((false, true), (Ink(pixels, 0, 3), Ink(pixels, 0, 0)));
        Assert.True(Ink(pixels, 1, 0));
        Assert.True(Ink(pixels, 3, 0));

        // Somebody who reads further up stays there, until they type.
        Press(KeyCode.PageUp, Modifiers.Shift);
        _shell.Write("\nmore");
        _view.ShowNew();
        Assert.True(Ink(Paint(), 0, 9));
        Open(_shell);
        Type("!");
        _view.ShowNew();
        Assert.True(Ink(Paint(), 3, 4));
    }

    [Fact]
    public void WhatIsSelectedIsCopiedAndPastedWithoutRunning()
    {
        var shell = Open(_shell);
        _shell.Write("0123456789abc\nrm x\n");
        _view.ShowNew();
        // From the 'a', which is in the second row, to behind the "rm".
        var left = _theme.Space;
        _surface.PointerDown(left + 1, 22);
        _surface.PointerMove(left + 16, 38);
        _surface.PointerUp(left + 16, 38);
        Press(KeyCode.C, Modifiers.Control | Modifiers.Shift);
        Assert.Equal("abc\nrm", _surface.Clipboard);
        Press(KeyCode.V, Modifiers.Control | Modifiers.Shift);
        Assert.Equal(Status.WouldBlock, _shell.Read(shell, out _));
        Press(KeyCode.Enter);
        Assert.Equal(Status.Ok, _shell.Read(shell, out var line));
        Assert.Equal("abc rm", line);

        // Nothing is selected any more.
        Press(KeyCode.C, Modifiers.Control | Modifiers.Shift);
        Assert.Equal("abc\nrm", _surface.Clipboard);
        Assert.False(_surface.KeyDown(new KeyPress(KeyCode.C, Modifiers.Control, 'c')));
    }

    private static string All(TerminalText text) => text.Between(default, new TextPlace(text.Last, int.MaxValue));

    private static ulong Open(ConsoleProxy console)
    {
        var ready = Notification.Create(out _);
        Assert.Equal(Status.Ok, console.Open(ready.ForSignalling(out _), out var session));
        return session;
    }

    private void Type(string text)
    {
        foreach (var each in text)
            _surface.KeyDown(new KeyPress(default, Modifiers.None, each));
    }

    private void Press(KeyCode code, Modifiers modifiers = Modifiers.None) => _surface.KeyDown(new KeyPress(code, modifiers));

    private uint[] Paint()
    {
        var pixels = new uint[_surface.Width * _surface.Height];
        _surface.Resize(_surface.Width, _surface.Height);
        _surface.Paint(new Canvas(pixels, _surface.Width, _surface.Height));
        return pixels;
    }

    // Whether there is a character: ink in the middle of its cell.
    private bool Ink(uint[] pixels, int row, int column) =>
        pixels[(((_theme.Space / 2) + (row * 16) + 8) * _surface.Width) + _theme.Space + (column * 8) + 4] == (_theme.Foreground & 0xFFFFFF);
}
