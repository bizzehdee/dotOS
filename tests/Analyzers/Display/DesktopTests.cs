using DotOS.Abi;
using DotOS.Api;
using DotOS.DisplaySubsystem;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Sdk.Testing;
using DotOS.Tests.Analyzers.Block;
using Xunit;
using Window = DotOS.Api.Window;

namespace DotOS.Tests.Analyzers.Display;

/// <summary>Windows (#95): who gets the keys and the pointer, what an app may have, whose buffers are whose, and the app's side of it in <see cref="Window"/>.</summary>
[Collection(BlockCollection.Name)]
public sealed class DesktopTests : IDisposable
{
    private const int Width = 320;
    private const int Height = 200;
    private const ulong First = (1UL << 32) + 7;         // as ApiNative counts apps
    private const ulong Second = (1UL << 32) + 8;
    private const uint Paper = 0x111111;

    private readonly int _buffersBefore = PageBuffer.Live;
    private readonly Screen _screen = new();
    private readonly Desktop _desktop;
    private readonly ScreenLock _lock = new();
    private readonly Dictionary<ulong, Notification> _lives = [];

    public DesktopTests()
    {
        _lock.Set(string.Empty, 0);
        _desktop = new Desktop(_screen, new Plain(), _lock);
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

    /// <summary>A program of the system's (#99) keeps its session after its end: its window goes all the same, and the next start is what the person waits for.</summary>
    [Fact]
    public void AProgramOfTheSystemsLeavesNoWindow()
    {
        Start(INativeApi.SoftwareBadge);
        var changed = Notification.Create(out _);
        Assert.Equal(Status.Ok, _desktop.Open(INativeApi.SoftwareBadge, "one", WindowKind.Resizable, changed.ForSignalling(out _), out var window));
        Assert.Equal(Status.Ok, _desktop.Present(INativeApi.SoftwareBadge, window, Filled(50, 50, 1), 50, 50, default, out _));
        _desktop.Sweep();
        Assert.Equal(1u, Seen(50, 70));
        changed.Close();
        _desktop.Sweep();
        Assert.Equal(Status.NotFound, _desktop.Close(INativeApi.SoftwareBadge, window));

        Press(KeyCode.A, 'a');
        Start(INativeApi.SoftwareBadge);
        Assert.Equal(["FocusGained"], Events(INativeApi.SoftwareBadge, Show(INativeApi.SoftwareBadge, 50, 50, 2)));
    }

    /// <summary>The system's file dialog (#186), each time: over the app that asked while that has the keys, which it gets back; and never over what is typed elsewhere.</summary>
    [Fact]
    public void AFileDialogBorrowsTheKeysOfWhoeverAsked()
    {
        Start(First);
        var first = Show(First, 100, 100, 1);
        Start(INativeApi.PickerBadge);
        for (var i = 0; i < 2; i++)
        {
            Press(KeyCode.A, 'a');
            Events(First, first);
            _desktop.ExpectFileDialog(First);
            var dialog = Show(INativeApi.PickerBadge, 50, 50, 2);
            Assert.Equal(["FocusGained"], Events(INativeApi.PickerBadge, dialog));
            Assert.Equal(["FocusLost"], Events(First, first));
            Press(KeyCode.B, 'b');
            Assert.Equal(Status.Ok, _desktop.Close(INativeApi.PickerBadge, dialog));
            Assert.Equal(["FocusGained"], Events(First, first));
        }

        // Asked for by an app that somebody has left, or by nobody.
        Start(Second);
        foreach (var app in new[] { Second, 0UL })
        {
            _desktop.ExpectFileDialog(app);
            var below = Show(INativeApi.PickerBadge, 50, 50, 3);
            Assert.Empty(Events(INativeApi.PickerBadge, below));
            Assert.Empty(Events(First, first));
            _desktop.Close(INativeApi.PickerBadge, below);
        }

        // The app has gone meanwhile: nobody gets them.
        _desktop.ExpectFileDialog(First);
        var last = Show(INativeApi.PickerBadge, 50, 50, 4);
        var other = Show(Second, 60, 60, 5);
        Assert.Equal(Status.Ok, _desktop.Close(First, first));
        Assert.Equal(Status.Ok, _desktop.Close(INativeApi.PickerBadge, last));
        Assert.Empty(Events(Second, other));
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
        _desktop.SetPrompting(1, "Really?");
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
        _desktop.SetPrompting(0, string.Empty);
        Assert.Equal(["FocusGained"], Events(First, window).Where(each => each.StartsWith("Focus", StringComparison.Ordinal)));
        Assert.False(_desktop.Key(InputEventKind.KeyUp, KeyCode.N, default, '\0'));
        Assert.DoesNotContain(Events(First, window), each => each.StartsWith("Key", StringComparison.Ordinal));
        Assert.Equal(1u, Seen(45, 45));
    }

    [Fact]
    public void BuffersGoBackAndForth()
    {
        Assert.Equal(Status.Ok, _desktop.Open(First, "a", WindowKind.Resizable, Changed(), out var window));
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
        Assert.Equal(Status.QuotaExceeded, _desktop.Open(First, "", WindowKind.Resizable, Changed(), out _));
        Assert.Equal(Status.InvalidArgument, _desktop.Open(Second, new string('x', 65), WindowKind.Resizable, Changed(), out _));
        var opened = 0;
        for (ulong app = 200; app < 210; app++)
        {
            Start(app);
            while (_desktop.Open(app, "", WindowKind.Resizable, Changed(), out _) == Status.Ok)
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
            Assert.True(_screen.Pixels.Count(pixel => pixel != Paper) >= 32 * 32, $"{x}, {y}");
        }
    }

    [Fact]
    public void AFrameMovesResizesAndCloses()
    {
        var window = Show(First, 100, 60, 1);               // its picture is at 32, 32
        Events(First, window);

        // By its title bar. The app hears nothing of it, as the pointer is not over the picture.
        Drag((33, 15), (63, 35));
        Assert.Equal((1u, 1u), (Seen(62, 52), Seen(161, 111)));
        Assert.Empty(Events(First, window));
        Drag((63, 35), (63, -100));                         // never above the screen
        Assert.Equal(1u, Seen(62, 28));
        _desktop.Move(First, window, 62, 52);
        Events(First, window);

        // At the corner on the right, and then the left edge: the right one stays where it is once the app gives the new size.
        Drag((163, 113), (183, 123));
        Assert.Equal(["ResizeWanted 120,70"], Events(First, window));
        Give(window, 120, 70);
        Drag((59, 90), (39, 95));
        Assert.Equal(["ResizeWanted 140,70"], Events(First, window));
        Give(window, 140, 70);
        Assert.Equal((1u, 1u), (Seen(42, 60), Seen(181, 60)));
        Drag((39, 90), (300, 90));                          // no smaller than its buttons
        Assert.Equal(["ResizeWanted 120,70"], Events(First, window));

        // It counts where the button is let go: 183 is the right edge, and close is the button beside it.
        Drag((165, 40), (60, 40));
        Assert.DoesNotContain("CloseWanted", Events(First, window));
        Click(165, 40);
        Assert.Contains("CloseWanted", Events(First, window));

        // One that keeps its size has no edges to pull and no button for it.
        _desktop.Close(First, window);
        var second = Show(Second, 100, 60, 2, WindowKind.Fixed);
        Events(Second, second);
        Drag((163, 125), (200, 150));
        Assert.DoesNotContain(Events(Second, second), each => each.StartsWith("ResizeWanted", StringComparison.Ordinal));

        void Give(ulong which, int width, int height)
        {
            Assert.Equal(Status.Ok, _desktop.Present(First, which, Filled(width, height, 1), (uint)width, (uint)height, default, out var old));
            old?.Close();
        }
    }

    [Fact]
    public void OneThatDoesNotAnswerIsStopped()
    {
        var window = Show(First, 50, 50, 1);
        PressAltF4();
        PressAltF4();
        Assert.Equal(["FocusGained", "CloseWanted"], Events(First, window));
        PressAltF4();
        for (var i = 0; i < 7; i++)
            _desktop.Sweep();
        PressAltF4();
        Assert.NotEqual(Status.Ok, _lives[First].Wait(1, out _));
        _desktop.Sweep();
        PressAltF4();
        Assert.Equal(Status.Ok, _lives[First].Wait(1, out var bits));
        Assert.Equal(IDisplay.StopBit, bits);

        void PressAltF4() => Assert.False(_desktop.Key(InputEventKind.KeyDown, KeyCode.F4, Modifiers.Alt, '\0'));
    }

    [Fact]
    public void AltAndTabGoThroughTheWindows()
    {
        var one = Show(First, 50, 50, 1);
        var two = Show(First, 50, 50, 2);
        var three = Show(First, 50, 50, 3);
        ulong[] all = [one, two, three];
        Assert.Equal(three, Focused());
        Tab();
        Assert.Equal(two, Focused());
        Release();
        // The one before is the next, and with more steps those further back.
        Tab();
        Assert.Equal(three, Focused());
        Tab();
        Assert.Equal(one, Focused());
        Tab(Modifiers.Shift);
        Assert.Equal(three, Focused());
        Release();
        Assert.All(all, each => Assert.DoesNotContain(Events(First, each), what => what.StartsWith("Key", StringComparison.Ordinal)));
        // A key that was held does not come to the window that has the focus then.
        Assert.False(_desktop.Key(InputEventKind.KeyUp, KeyCode.Tab, default, '\0'));
        Assert.Empty(Events(First, three));

        ulong Focused()
        {
            foreach (var each in all)
            {
                _desktop.Key(InputEventKind.KeyDown, KeyCode.Q, Modifiers.Alt, 'q');
                if (Events(First, each).Contains("KeyDown Q q"))
                    return each;
            }

            return 0;
        }

        void Tab(Modifiers more = default) => Assert.False(_desktop.Key(InputEventKind.KeyDown, KeyCode.Tab, Modifiers.Alt | more, '\t'));

        void Release() => _desktop.Key(InputEventKind.KeyUp, KeyCode.LeftAlt, default, '\0');
    }

    [Fact]
    public void ADesktopThatEndedBeforeItWasKnownLeavesNothing()
    {
        // Display was started again, and the desktop brought its windows before it said that it is the desktop. Then it ended. ApiNative does not know that.
        const ulong desktop = INativeApi.DesktopBadge;
        Start(desktop);
        var first = Notification.Create(out _);
        Assert.Equal(Status.Ok, _desktop.Open(desktop, "", WindowKind.Background, first.ForSignalling(out _), out var window));
        Assert.Equal(Status.Ok, _desktop.Present(desktop, window, Filled(Width, Height, 3), Width, Height, default, out _));
        Assert.Equal(Status.Ok, _desktop.Open(desktop, "", WindowKind.Bar, first.ForSignalling(out _), out window));
        Assert.Equal(Status.Ok, _desktop.Present(desktop, window, Filled(Width, 20, 4), Width, 20, default, out _));
        first.Close();

        Assert.Equal(Status.Ok, _desktop.AsDesktop(Changed().ForSignalling(out _)));
        Start(desktop);
        Show(desktop, Width, Height, 5, WindowKind.Background);
        Show(desktop, Width, 20, 6, WindowKind.Bar);
        Assert.Equal((5u, 6u), (Seen(300, 100), Seen(0, 199)));
    }

    [Fact]
    public void TheArrowsWithSuperDoWhatTheMouseDoes()
    {
        Assert.Equal(Status.Ok, _desktop.AsDesktop(Changed().ForSignalling(out _)));
        var window = Show(First, 130, 60, 1, WindowKind.Resizable);
        var place = (X: 32, Y: 32);
        Assert.Equal((1u, 1u), (Seen(place.X, place.Y), Seen(place.X + 129, place.Y + 59)));
        Events(First, window);
        Arrow(KeyCode.Right, Modifiers.Shift);
        Arrow(KeyCode.Down, Modifiers.Shift);
        Assert.Equal((1u, 1u), (Seen(64, 64), Seen(64 + 129, 64 + 59)));
        Assert.NotEqual(1u, Seen(40, 70));
        Assert.Empty(Events(First, window));

        Arrow(KeyCode.Right, Modifiers.Control);
        Assert.Equal(["ResizeWanted 162,60"], Events(First, window));
        Arrow(KeyCode.Up, default);
        Assert.Equal([$"ResizeWanted {Width},{Height - 28}"], Events(First, window));
        // Neither moved nor resized while it has all of the screen.
        Arrow(KeyCode.Left, Modifiers.Shift);
        Arrow(KeyCode.Left, Modifiers.Control);
        Arrow(KeyCode.Up, default);
        Assert.Empty(Events(First, window));
        Arrow(KeyCode.Down, default);
        Assert.Equal(["ResizeWanted 130,60"], Events(First, window));
        Assert.Equal(1u, Seen(64, 64));
        Arrow(KeyCode.Down, default);
        Assert.Equal((Status.Ok, WindowStates.Minimized), (_desktop.WindowAt(0, out _, out _, out _, out var states), states));

        void Arrow(KeyCode code, Modifiers more)
        {
            Assert.False(_desktop.Key(InputEventKind.KeyDown, code, Modifiers.Gui | more, '\0'));
            Assert.False(_desktop.Key(InputEventKind.KeyUp, code, Modifiers.Gui | more, '\0'));
        }
    }

    [Fact]
    public void TheDesktopIsThereInsteadOfTheConsole()
    {
        const ulong desktop = INativeApi.DesktopBadge;
        var window = Show(First, 50, 50, 1);
        Assert.Equal(Status.MissingRights, _desktop.Open(First, "", WindowKind.Bar, Changed(), out _));
        Assert.Equal(Status.PeerDied, _desktop.WindowAt(0, out _, out _, out _, out _));
        var changed = Changed();
        Assert.Equal(Status.Ok, _desktop.AsDesktop(changed.ForSignalling(out _)));
        Start(desktop);
        Assert.Equal(0u, Seen(300, 100));                   // no console any more
        Show(desktop, Width, Height, 5, WindowKind.Background);
        var bar = Show(desktop, Width, 20, 6, WindowKind.Bar);
        Assert.Equal((1u, 5u, 6u), (Seen(40, 40), Seen(300, 100), Seen(0, 199)));

        // Typed for nobody.
        Click(300, 100);
        Assert.False(Press(KeyCode.A, 'a'));

        // The bar is always there, and a click on it takes the keys from nobody.
        Assert.Equal(Status.Ok, _desktop.WindowAt(0, out var number, out var name, out _, out var states));
        Assert.Equal(($"app {First}", WindowStates.None), (name, states));
        Assert.Equal(Status.NotFound, _desktop.WindowAt(1, out _, out _, out _, out _));
        Assert.Equal(Status.Ok, _desktop.Activate(number));
        Click(5, 190);
        Assert.Contains("ButtonUp 0 5,10", Events(desktop, bar));
        Assert.Equal((Status.Ok, WindowStates.Focused), (_desktop.WindowAt(0, out _, out _, out _, out states), states));
        _desktop.Move(First, window, 32, 1000);
        Assert.Equal(6u, Seen(40, 185));
        Events(First, window);

        // Maximized it leaves the bar its place, and comes back to where it was.
        _desktop.Move(First, window, 32, 32);
        Click(32 + 50 - 32 - 16, 15);
        Assert.Equal([$"ResizeWanted {Width},{Height - 20 - 28}"], Events(First, window));
        Click(32 + 50 - 32 - 16 - 32, 15);
        Assert.Equal(["ResizeWanted 50,50"], Events(First, window));
        Assert.Equal((1u, 5u), (Seen(32, 32), Seen(20, 32)));

        // Minimized it is still known.
        Assert.Equal(Status.Ok, _desktop.Minimize(number));
        Assert.Equal(5u, Seen(40, 40));
        Assert.Equal((Status.Ok, WindowStates.Minimized), (_desktop.WindowAt(0, out _, out _, out _, out states), states));
        Assert.Equal(Status.Ok, _desktop.Activate(number));
        Assert.Equal(1u, Seen(40, 40));

        // The key alone is for the launcher, and with another it is not.
        changed.Wait(1, out _);
        Gui(InputEventKind.KeyDown);
        Gui(InputEventKind.KeyUp);
        Assert.Equal(Status.Ok, changed.Wait(1, out var bits));
        Assert.Equal(IDisplay.LauncherBit, bits & IDisplay.LauncherBit);
        Assert.Equal(0ul, (IDisplay.LauncherBit | IDisplay.WindowsBit) & IAppDisplay.EventBit);
        Gui(InputEventKind.KeyDown);
        Press(KeyCode.B, 'b');
        Gui(InputEventKind.KeyUp);
        Assert.NotEqual(Status.Ok, changed.Wait(1, out _));

        // A trusted prompt is above all of it, also above what comes then.
        _desktop.SetPrompting(1, "Really?");
        var covered = (Seen(40, 40), Seen(0, 199));
        Assert.DoesNotContain(covered.Item1, (uint[])[1, 5, 6, Paper]);
        Show(desktop, 30, 30, 7, WindowKind.Popup);
        Assert.Equal(covered.Item2, Seen(5, 170));
        Assert.False(Press(KeyCode.Y, 'y'));                // for the prompt, and not for the console's text
        _desktop.SetPrompting(0, string.Empty);
        Assert.Equal((1u, 7u), (Seen(40, 40), Seen(5, 170)));

        // Without the desktop the windows stay, and after ten seconds the console is back.
        changed.Close();
        _desktop.Sweep();
        Assert.Equal((1u, 0u), (Seen(40, 40), Seen(0, 199)));
        for (var i = 0; i < 40; i++)
            _desktop.Sweep();
        Assert.Equal((1u, Paper), (Seen(40, 40), Seen(0, 199)));
        Click(300, 100);
        Assert.True(Press(KeyCode.A, 'a'));

        void Gui(InputEventKind kind) => Assert.False(_desktop.Key(kind, KeyCode.LeftGui, default, '\0'));
    }

    [Fact]
    public void AFrameSaysWhichAppItIs()
    {
        var frame = new Frame("notes", new Plain(), 200, 40, false, true) { Title = "of somebody\nelse", IsActive = true };
        var plain = new Frame("notes", new Plain(), 200, 40, false, true) { IsActive = true };
        var other = new Frame("mail", new Plain(), 200, 40, false, true) { IsActive = true };
        Assert.Equal(Row(frame, 0, 52), Row(plain, 0, 52));
        Assert.NotEqual(Row(frame, 52, 80), Row(plain, 52, 80));
        Assert.NotEqual(Row(other, 0, 52), Row(plain, 0, 52));

        // In parts of any width it is the same.
        var random = new Random(97);
        for (var y = 0; y < frame.Height; y++)
        {
            var whole = new uint[frame.Width];
            frame.CopyRow(0, y, whole);
            var from = random.Next(frame.Width);
            var part = new uint[random.Next(1, frame.Width - from + 1)];
            frame.CopyRow(from, y, part);
            Assert.Equal(whole[from..(from + part.Length)], part);
        }

        static uint[] Row(Frame frame, int from, int to)
        {
            var all = new List<uint>();
            for (var y = 0; y < Frame.TitleHeight; y++)
            {
                var row = new uint[to - from];
                frame.CopyRow(from, y, row);
                all.AddRange(row);
            }

            return [.. all];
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

        var heard = new List<string>();
        window.FocusChanged += hasFocus => heard.Add("focus " + hasFocus);
        window.Shown += () => heard.Add("shown");
        window.Restored += () => heard.Add("restored");
        app.RunEvents();
        app.RunEvents();
        Assert.Equal(["focus True", "shown"], heard);

        // Display ends, and the picture is back once the app hears of it.
        _desktop.EndAll();
        Start(First);
        HostIpc.Stop(endpoint);
        app.GrantWindows(HostIpc.Serve(new AppDisplayDispatcher(new PlayedDisplay(_desktop, First))));
        app.RunEvents();
        Check(60, 50, pixels, 64);
        Assert.Equal("restored", heard[^1]);
        Assert.False(window.IsClosed);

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWindowThatCameWhileTheScreenWasCoveredGetsTheKeysAfterThat(bool isUsed)
    {
        // As at the start, until Display knows whether there is a lock.
        var starting = new ScreenLock();
        var desktop = new Desktop(_screen, new Plain(), starting);
        var life = Notification.Create(out _);
        desktop.OpenApp(First, "first", life.ForSignalling(out _));
        Assert.Equal(Status.Ok, desktop.Open(First, "", WindowKind.Fixed, Changed(), out var window));
        Assert.Equal(Status.Ok, desktop.Present(First, window, Filled(10, 10, 3), 10, 10, default, out _));
        Assert.Equal(Status.WouldBlock, desktop.NextEvent(First, window, out _));
        if (isUsed)
            desktop.Key(InputEventKind.KeyDown, KeyCode.X, default, 'x');
        starting.Set(string.Empty, 0);
        desktop.LockChanged();
        Assert.Equal(isUsed ? Status.WouldBlock : Status.Ok, desktop.NextEvent(First, window, out var value));
        Assert.Equal(isUsed ? WindowEventKind.None : WindowEventKind.FocusGained, value.Kind);
        desktop.EndAll();
    }

    [Fact]
    public void AnAppHearsOnceThatItsPictureIsShown()
    {
        var changed = Changed();
        Assert.Equal(Status.Ok, _desktop.Open(First, "", WindowKind.Fixed, changed.ForSignalling(out _), out var window));
        Assert.Equal(Status.Ok, _desktop.Present(First, window, Filled(10, 10, 3), 10, 10, default, out _));
        while (_desktop.NextEvent(First, window, out var before) == Status.Ok)
            Assert.NotEqual(WindowEventKind.Shown, before.Kind);
        changed.Poll(out _);
        _desktop.Draw();
        Assert.Equal((Status.Ok, IAppDisplay.EventBit), (changed.Poll(out var bits), bits));
        // Whatever comes after it does not push it out.
        for (var i = 0; i < WindowEvents.Capacity + 10; i++)
            _desktop.Key(i % 2 == 0 ? InputEventKind.KeyDown : InputEventKind.KeyUp, KeyCode.X, default, 'x');
        var shown = 0;
        while (_desktop.NextEvent(First, window, out var each) == Status.Ok)
            shown += each.Kind == WindowEventKind.Shown ? 1 : 0;
        Assert.Equal(1, shown);
        _desktop.Draw();
        Assert.Equal(Status.WouldBlock, _desktop.NextEvent(First, window, out _));

        // The app waits, and is woken when its window goes.
        changed.Poll(out _);
        _desktop.EndAll();
        Assert.Equal((Status.Ok, IAppDisplay.EventBit), (changed.Poll(out bits), bits));
        Assert.Equal(Status.PeerDied, _desktop.NextEvent(First, window, out _));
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

    private ulong Open(ulong app, WindowKind kind = WindowKind.Resizable)
    {
        Assert.Equal(Status.Ok, _desktop.Open(app, "", kind, Changed(), out var window));
        return window;
    }

    private Status Present(ulong app, ulong window, PageBuffer buffer) => _desktop.Present(app, window, buffer, 1, 1, default, out _);

    private ulong Show(ulong app, int width, int height, uint colour, WindowKind kind = WindowKind.Resizable)
    {
        var window = Open(app, kind);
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

    private void Drag((int X, int Y) from, (int X, int Y) to)
    {
        _desktop.PointerBy(-10_000, -10_000, default);
        _desktop.PointerBy(from.X, from.Y, default);
        _desktop.Button(0, true, default);
        _desktop.PointerBy(to.X - from.X, to.Y - from.Y, default);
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
            // That a picture is on the screen depends on when this draws.
            if (each.Kind == WindowEventKind.Shown)
                continue;
            all.Add(each.Kind switch
            {
                WindowEventKind.KeyDown or WindowEventKind.KeyRepeat => $"{each.Kind} {each.Code} {each.Character}",
                WindowEventKind.KeyUp => $"{each.Kind} {each.Code}",
                WindowEventKind.ButtonDown or WindowEventKind.ButtonUp => $"{each.Kind} {each.Button} {each.X},{each.Y}",
                WindowEventKind.PointerMove or WindowEventKind.Wheel or WindowEventKind.ResizeWanted => $"{each.Kind} {each.X},{each.Y}",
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

        public Status Open(string title, WindowKind kind, Notification changed, out ulong window) => desktop.Open(app, title, kind, changed.ForSignalling(out _), out window);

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
