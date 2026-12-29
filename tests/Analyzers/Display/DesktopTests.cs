using DotKernel.Abi;
using DotKernel.Api;
using DotKernel.DisplaySubsystem;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.Sdk.Testing;
using DotKernel.Tests.Analyzers.Block;
using Xunit;
using Window = DotKernel.Api.Window;

namespace DotKernel.Tests.Analyzers.Display;

/// <summary>Windows (#95): who gets the keys and the pointer, what an app may have, whose buffers are whose, and the app's side of it in <see cref="Window"/>.</summary>
[Collection(BlockCollection.Name)]
public sealed class DesktopTests : IDisposable
{
    private const int Width = 320;
    private const int Height = 200;
    private const ulong First = 7;
    private const ulong Second = 8;
    private const uint Paper = 0x111111;

    private readonly int _buffersBefore = PageBuffer.Live;
    private readonly Screen _screen = new();
    private readonly Desktop _desktop;
    private readonly Dictionary<ulong, Notification> _lives = [];

    public DesktopTests()
    {
        _desktop = new Desktop(_screen, new Plain());
        Start(First);
        Start(Second);
    }

    public void Dispose()
    {
        _desktop.EndAll();
        Assert.Equal(_buffersBefore, PageBuffer.Live);
    }

    [Fact]
    public void KeysGoToTheFocusAndNeverToTwo()
    {
        Assert.True(Press(KeyCode.A, 'a'));                 // the console's
        var window = Show(First, 50, 50, 1);
        // Somebody had typed since the app asked for windows: it does not get the keys, nor the rest of one that is held.
        Assert.False(_desktop.Key(InputEventKind.KeyUp, KeyCode.A, default, '\0'));
        Assert.True(Press(KeyCode.B, 'b'));
        Assert.Empty(Events(First, window));

        // A click gives it the focus, and the held B is nobody's then.
        Click(40, 40);
        Assert.Equal(["PointerMove 8,8", "FocusGained", "ButtonDown 0 8,8", "ButtonUp 0 8,8"], Events(First, window));
        Assert.False(_desktop.Key(InputEventKind.KeyRepeat, KeyCode.B, default, 'b'));
        Assert.False(_desktop.Key(InputEventKind.KeyUp, KeyCode.B, default, '\0'));
        Assert.Empty(Events(First, window));
        Assert.False(Press(KeyCode.C, 'c'));
        Assert.False(_desktop.Key(InputEventKind.KeyRepeat, KeyCode.C, default, 'c'));
        Assert.False(_desktop.Key(InputEventKind.KeyUp, KeyCode.C, default, '\0'));
        Assert.Equal(["KeyDown C c", "KeyRepeat C c", "KeyUp C"], Events(First, window));

        // And a click beside it gives them back.
        Click(200, 150);
        Assert.Equal(["PointerLeft", "FocusLost"], Events(First, window));
        Assert.True(Press(KeyCode.D, 'd'));
        Assert.Empty(Events(First, window));
    }

    [Fact]
    public void ANewWindowTakesTheKeysOnlyWhenNobodyIsTyping()
    {
        var first = Show(First, 100, 100, 1);
        Assert.Equal(["FocusGained"], Events(First, first));
        Assert.False(Press(KeyCode.A, 'a'));

        // The other app's comes below the one in use, and its own on top.
        var other = Show(Second, 100, 100, 2);
        Assert.Empty(Events(Second, other));
        Assert.Equal(1u, Seen(70, 70));
        Assert.Equal(2u, Seen(140, 140));
        var dialogue = Show(First, 40, 20, 3);
        Assert.Equal(["KeyDown A a", "FocusLost"], Events(First, first));
        Assert.Equal(["FocusGained"], Events(First, dialogue));
        Assert.Equal(3u, Seen(100, 100));

        // After a dialogue the app's other window has them again, and after that the console, not the stranger's.
        Assert.Equal(Status.Ok, _desktop.Close(First, dialogue));
        Assert.Equal(["FocusGained"], Events(First, first));
        Assert.Equal(Status.Ok, _desktop.Close(First, first));
        Assert.True(Press(KeyCode.A, 'a'));
        Assert.Empty(Events(Second, other));

        // An app that starts after the last key is what the person waits for.
        Start(9);
        Assert.Equal(["FocusGained"], Events(9, Show(9, 10, 10, 4)));
    }

    [Fact]
    public void AButtonThatIsHeldKeepsThePointer()
    {
        var first = Show(First, 50, 50, 1);
        var second = Show(First, 50, 50, 2);
        Assert.Equal(Status.Ok, _desktop.Move(First, second, 100, 20));
        Events(First, first);
        Events(First, second);
        _desktop.PointerBy(35 - (Width / 2), 35 - (Height / 2), default);
        _desktop.Button(0, true, default);
        _desktop.PointerBy(100, 0, default);
        _desktop.Button(1, true, default);
        _desktop.Button(0, false, default);
        _desktop.PointerBy(-134, -34, default);
        Assert.Equal(["FocusLost"], Events(First, second));
        _desktop.Button(1, false, default);
        Assert.Equal(["PointerMove 3,3", "FocusGained", "ButtonDown 0 3,3", "PointerMove 103,3", "ButtonDown 1 103,3", "ButtonUp 0 103,3", "PointerMove -31,-31", "ButtonUp 1 -31,-31", "PointerLeft"],
            Events(First, first));

        // Pressed on the console, it goes to no window that it crosses. A button that nobody pressed, or that does not exist, is nothing.
        _desktop.Button(0, true, default);
        _desktop.PointerAt(32767 * 110 / Width, 32767 * 30 / Height, default);
        _desktop.Button(3, false, default);
        _desktop.Button(200, true, default);
        Assert.Empty(Events(First, second));
        _desktop.Button(0, false, default);
        _desktop.Wheel(0, 1, default);
        Assert.Equal(["Wheel 0,1"], Events(First, second));
        // Moves that nobody fetched are one.
        _desktop.PointerBy(1, 0, default);
        _desktop.PointerBy(1, 0, default);
        Assert.Single(Events(First, second));
    }

    [Fact]
    public void ATrustedPromptIsAboveAllAndTakesTheKeys()
    {
        var window = Show(First, 100, 100, 1);
        Assert.False(Press(KeyCode.Y, 'y'));
        Events(First, window);
        _desktop.SetPrompting(true);
        Assert.Equal(Paper, Seen(45, 45));
        Assert.Equal(["FocusLost"], Events(First, window));
        // What was held is no part of the answer.
        Assert.False(_desktop.Key(InputEventKind.KeyRepeat, KeyCode.Y, default, 'y'));
        Assert.True(Press(KeyCode.N, 'n'));
        Click(50, 50);
        _desktop.Wheel(0, 1, default);
        // A window that comes now stays below, too.
        var late = Show(First, 100, 100, 2);
        Assert.Equal(Paper, Seen(80, 80));
        Assert.Empty(Events(First, window));
        Assert.Empty(Events(First, late));
        _desktop.SetPrompting(false);
        Assert.Equal(["FocusGained"], Events(First, window).Where(each => each.StartsWith("Focus", StringComparison.Ordinal)));
        Assert.False(_desktop.Key(InputEventKind.KeyUp, KeyCode.N, default, '\0'));
        Assert.DoesNotContain(Events(First, window), each => each.StartsWith("Key", StringComparison.Ordinal));
        Assert.Equal(1u, Seen(45, 45));
    }

    [Fact]
    public void BuffersGoBackAndForth()
    {
        Assert.Equal(Status.Ok, _desktop.Open(First, "a", Changed(), out var window));
        var one = Filled(64, 64, 1);
        Assert.Equal(Status.Ok, _desktop.Present(First, window, one, 64, 64, default, out var back));
        Assert.Null(back);
        Assert.Equal(1u, Seen(40, 40));

        // Only what is said to have changed is drawn.
        var two = Filled(64, 64, 2);
        Assert.Equal(Status.Ok, _desktop.Present(First, window, two, 64, 64, [4, 0, 4, 0, 8, 0, 8, 0], out back));
        Assert.Same(one, back);
        Assert.Equal((1u, 2u), (Seen(35, 35), Seen(40, 40)));

        // Another size, and what it no longer covers is the console again.
        Assert.Equal(Status.Ok, _desktop.Present(First, window, one, 20, 20, default, out back));
        Assert.Same(two, back);
        Assert.Equal((1u, Paper), (Seen(40, 40), Seen(60, 60)));

        foreach (var (width, height, areas) in new (uint, uint, int)[] { (0, 5, 0), (5, 0, 0), (Width + 1, 5, 0), (5, Height + 1, 0), (64, 65, 0), (uint.MaxValue, uint.MaxValue, 0), (5, 5, 7), (5, 5, 17 * 8) })
            Assert.Equal(Status.InvalidArgument, _desktop.Present(First, window, two, width, height, new byte[areas], out back));
        Assert.Null(back);
        two.Close();

        // An area far outside is no trouble, and neither is a window that is somebody else's.
        Assert.Equal(Status.Ok, _desktop.Present(First, window, two = Filled(20, 20, 5), 20, 20, [255, 255, 255, 255, 255, 255, 255, 255], out back));
        back!.Close();
        Assert.Equal(1u, Seen(40, 40));
        Assert.Equal(Status.NotFound, _desktop.Close(Second, window));
        Assert.Equal(Status.PeerDied, _desktop.Close(99, window));
        Assert.Equal(Status.NotFound, _desktop.NextEvent(Second, window, out _));
    }

    [Fact]
    public void NoAppTakesMoreThanItsShare()
    {
        var screenPages = ((Width * Height * 4) + PageBuffer.PageBytes - 1) / PageBuffer.PageBytes;
        for (ulong app = 100; app < 104; app++)
        {
            Start(app);
            for (var i = 0; i < Desktop.MaxAppScreens; i++)
                Assert.Equal(Status.Ok, Present(app, Open(app), PageBuffer.Allocate(screenPages, out _)));
            // What counts is what the buffer has, not what is shown of it.
            var more = PageBuffer.Allocate(1, out _);
            Assert.Equal(Status.QuotaExceeded, Present(app, Open(app), more));
            more.Close();
        }

        // Four have all there is for everybody.
        var none = PageBuffer.Allocate(1, out _);
        var last = Open(First);
        Assert.Equal(Status.QuotaExceeded, Present(First, last, none));
        End(100);
        Assert.Equal(Status.Ok, Present(First, last, none));

        for (var i = 1; i < Desktop.MaxAppWindows; i++)
            Open(First);
        Assert.Equal(Status.QuotaExceeded, _desktop.Open(First, "", Changed(), out _));
        Assert.Equal(Status.InvalidArgument, _desktop.Open(Second, new string('x', 65), Changed(), out _));
        var opened = 0;
        for (ulong app = 200; app < 210; app++)
        {
            Start(app);
            while (_desktop.Open(app, "", Changed(), out _) == Status.Ok)
                opened++;
        }

        // 16 of the first, and 3 of each of the three that still have all their screens.
        Assert.Equal(Desktop.MaxWindows - Desktop.MaxAppWindows - 9, opened);
    }

    [Fact]
    public void WhatAnAppHadGoesWithIt()
    {
        var window = Show(First, 100, 100, 1);
        _desktop.PointerBy(45 - (Width / 2), 50 - (Height / 2), default);
        _desktop.Button(0, true, default);
        Assert.False(Press(KeyCode.A, 'a'));
        End(First);
        Assert.Equal(Paper, Seen(60, 60));
        Assert.True(Press(KeyCode.B, 'b'));
        _desktop.PointerBy(1, 1, default);
        _desktop.Button(0, false, default);
        Assert.Equal(Status.PeerDied, _desktop.NextEvent(First, window, out _));

        // Started again before anybody looked, it does not find what the one before had.
        var second = Show(Second, 10, 10, 2);
        _lives[Second].Close();
        Start(Second);
        Assert.Equal(Status.NotFound, _desktop.Close(Second, second));
        // But asking twice is no new start.
        second = Show(Second, 10, 10, 2);
        var old = _lives[Second];
        Start(Second);
        old.Close();
        _desktop.Sweep();
        Assert.Equal(Status.Ok, _desktop.Close(Second, second));
    }

    [Fact]
    public void SomeOfAWindowIsAlwaysThere()
    {
        var window = Show(First, 50, 40, 1);
        foreach (var (x, y) in new[] { (int.MinValue, int.MinValue), (int.MaxValue, int.MaxValue), (-1000, 1000), (1000, -1000) })
        {
            Assert.Equal(Status.Ok, _desktop.Move(First, window, x, y));
            _desktop.Draw();
            Assert.True(_screen.Pixels.Count(pixel => pixel == 1) >= 32 * 32, $"{x}, {y}");
        }
    }

    [Fact]
    public async Task AWindowOutlivesDisplay()
    {
        using var app = HostApi.Start("window-app");
        app.Use();
        Assert.Equal(Status.NotFound, Window.Open("none", 10, 10, out _));

        var display = new PlayedDisplay(_desktop, First);
        var endpoint = HostIpc.Serve(new AppDisplayDispatcher(display));
        app.GrantWindows(endpoint);
        Assert.Equal(Status.InvalidArgument, Window.Open("large", Width + 1, 10, out _));
        Assert.Equal(Status.Ok, Window.Open("one", 60, 50, out var window));
        var random = new Random(95);
        var pixels = new uint[60 * 50];
        for (var i = 0; i < 100; i++)
        {
            var (left, top) = (random.Next(-5, 60), random.Next(-5, 50));
            var (width, height) = (random.Next(0, 30), random.Next(0, 30));
            for (var y = Math.Max(0, top); y < Math.Min(50, top + height); y++)
            {
                for (var x = Math.Max(0, left); x < Math.Min(60, left + width); x++)
                    window.Pixels[(y * 60) + x] = pixels[(y * 60) + x] = (uint)random.Next(1, 1 << 24);
            }

            if (i == 0)
                (left, top, width, height) = (0, 0, 60, 50);
            Assert.Equal(Status.Ok, window.Show(left, top, width, height));
            Check(window.Width, window.Height, pixels);
        }

        Assert.Equal(Status.Ok, window.Wait(1_000_000_000, out var bits));
        Assert.Equal(IAppDisplay.EventBit | IAppDisplay.ShownBit, bits);
        Assert.Equal(Status.Ok, window.Next(out var input));
        Assert.Equal(WindowEventKind.FocusGained, input.Kind);
        Assert.Equal(Status.WouldBlock, window.Next(out _));

        // Display ends, and the picture is back with the next call.
        _desktop.EndAll();
        Start(First);
        HostIpc.Stop(endpoint);
        app.GrantWindows(HostIpc.Serve(new AppDisplayDispatcher(new PlayedDisplay(_desktop, First))));
        Assert.Equal(Status.WouldBlock, window.Next(out _));
        Check(60, 50, pixels, 64);

        window.Resize(20, 10);
        Array.Fill(window.Pixels, 9u);
        Assert.Equal(Status.Ok, window.Show());
        Assert.Equal(9u, Seen(70, 70));
        Assert.Equal(Paper, Seen(90, 90));
        window.Close();
        Assert.Equal(Paper, Seen(70, 70));
        await Task.CompletedTask;

        void Check(int width, int height, uint[] expected, int at = 32)
        {
            _desktop.Draw();
            for (var i = 0; i < expected.Length; i++)
                Assert.Equal(expected[i], _screen.Pixels[((at + (i / width)) * Width) + at + (i % width)]);
        }
    }

    private void Start(ulong app)
    {
        var life = Notification.Create(out _);
        _lives[app] = life;
        _desktop.OpenApp(app, "app " + app, life.ForSignalling(out _));
    }

    private void End(ulong app)
    {
        _lives[app].Close();
        _desktop.Sweep();
    }

    private ulong Open(ulong app)
    {
        Assert.Equal(Status.Ok, _desktop.Open(app, "", Changed(), out var window));
        return window;
    }

    private Status Present(ulong app, ulong window, PageBuffer buffer) => _desktop.Present(app, window, buffer, 1, 1, default, out _);

    private ulong Show(ulong app, int width, int height, uint colour)
    {
        var window = Open(app);
        Assert.Equal(Status.Ok, _desktop.Present(app, window, Filled(width, height, colour), (uint)width, (uint)height, default, out _));
        return window;
    }

    private bool Press(KeyCode code, char character) => _desktop.Key(InputEventKind.KeyDown, code, default, character);

    private void Click(int x, int y)
    {
        _desktop.PointerBy(-10_000, -10_000, default);
        _desktop.PointerBy(x, y, default);
        _desktop.Button(0, true, default);
        _desktop.Button(0, false, default);
    }

    private uint Seen(int x, int y)
    {
        _desktop.Draw();
        return _screen.Pixels[(y * Width) + x];
    }

    private List<string> Events(ulong app, ulong window)
    {
        var all = new List<string>();
        while (_desktop.NextEvent(app, window, out var each) == Status.Ok)
        {
            all.Add(each.Kind switch
            {
                WindowEventKind.KeyDown or WindowEventKind.KeyRepeat => $"{each.Kind} {each.Code} {each.Character}",
                WindowEventKind.KeyUp => $"{each.Kind} {each.Code}",
                WindowEventKind.ButtonDown or WindowEventKind.ButtonUp => $"{each.Kind} {each.Button} {each.X},{each.Y}",
                WindowEventKind.PointerMove or WindowEventKind.Wheel => $"{each.Kind} {each.X},{each.Y}",
                _ => each.Kind.ToString(),
            });
        }

        return all;
    }

    private static Notification Changed() => Notification.Create(out _);

    private static PageBuffer Filled(int width, int height, uint colour)
    {
        var buffer = PageBuffer.Allocate(((width * height * 4) + PageBuffer.PageBytes - 1) / PageBuffer.PageBytes, out _);
        var pixels = new uint[width * height];
        Array.Fill(pixels, colour);
        Assert.Equal(Status.Ok, buffer.Write(0, pixels));
        return buffer;
    }

    private sealed class Plain : IPixels
    {
        public void CopyRow(int x, int y, Span<uint> into) => into.Fill(Paper);
    }

    private sealed class Screen : IScreen
    {
        public uint[] Pixels { get; } = new uint[DesktopTests.Width * DesktopTests.Height];

        public int Width => DesktopTests.Width;

        public int Height => DesktopTests.Height;

        public void WriteRow(int x, int y, ReadOnlySpan<uint> pixels) => pixels.CopyTo(Pixels.AsSpan((y * Width) + x));
    }

    /// <summary>What the subsystem's own service does, for one app.</summary>
    private sealed class PlayedDisplay(Desktop desktop, ulong app) : IAppDisplay
    {
        public Status ScreenSize(out uint width, out uint height)
        {
            (width, height) = (Width, Height);
            return Status.Ok;
        }

        public Status Open(string title, Notification changed, out ulong window) => desktop.Open(app, title, changed.ForSignalling(out _), out window);

        public Status Close(ulong window) => desktop.Close(app, window);

        public Status SetTitle(ulong window, string title) => desktop.SetTitle(app, window, title);

        public Status Move(ulong window, int x, int y) => desktop.Move(app, window, x, y);

        public Status Present(ulong window, MemoryObject buffer, uint width, uint height, ReadOnlySpan<byte> areas, out MemoryObject replaced)
        {
            var opened = PageBuffer.Open(buffer, out _);
            var status = desktop.Present(app, window, opened, width, height, areas, out var old);
            replaced = (status == Status.Ok ? old : opened)?.Detach() ?? default;
            return status;
        }

        public Status NextEvent(ulong window, out WindowEventKind kind, out KeyCode code, out Modifiers modifiers, out char character, out int x, out int y, out byte button)
        {
            var status = desktop.NextEvent(app, window, out var value);
            (kind, code, modifiers, character, x, y, button) = (value.Kind, value.Code, value.Modifiers, value.Character, value.X, value.Y, value.Button);
            return status;
        }
    }
}
