using DotOS.Abi;
using DotOS.Api;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Sdk.Testing;
using DotOS.Tests.Analyzers.Block;
using Xunit;

namespace DotOS.Tests.Analyzers.Gui;

/// <summary>The app's loop (#218): what runs, in which order and on which thread, and when it ends.</summary>
[Collection(BlockCollection.Name)]
public sealed class AppTests : IDisposable
{
    private const ulong Second = 1_000_000_000;
    private readonly HostApi _app = HostApi.Start("app");
    private readonly List<string> _said = [];

    public void Dispose() => _app.Dispose();

    [Fact]
    public void WithoutAnythingToDoItEnds()
    {
        Assert.Equal(Status.Ok, App.Run());
        // What was posted is done first, and what that posts.
        App.Post(() => App.Post(() => _said.Add("posted")));
        Assert.Equal(Status.Ok, App.Run());
        Assert.Equal(["posted"], _said);
        // A timer is no reason to stay.
        App.After(Second, () => _said.Add("late"));
        Assert.Equal(Status.Ok, App.Run());
        Assert.Equal(["posted"], _said);
    }

    [Fact]
    public void TimersComeInTheirOrder()
    {
        App.After(3 * Second, () => _said.Add("3"));
        App.After(1 * Second, () => _said.Add("1"));
        var cancelled = App.After(2 * Second, () => _said.Add("2"));
        AppTimer? each = null;
        each = App.Every(2 * Second, () =>
        {
            _said.Add("each");
            if (_said.Count(said => said == "each") == 3)
                each!.Cancel();
        });
        _app.RunEvents();
        Assert.Empty(_said);
        cancelled.Cancel();
        Pass(4);
        // Late: not twice for the time that it missed.
        Assert.Equal(["1", "each", "3"], _said);
        Pass(2);
        Pass(2);
        Pass(2);
        Assert.Equal(["1", "each", "3", "each", "each"], _said);

        void Pass(ulong seconds)
        {
            _app.Advance(seconds * Second);
            _app.RunEvents();
        }
    }

    [Fact]
    public void ItSleepsUntilATimerIsDueOrSomebodyPosts()
    {
        App.RunsWithoutWindows = true;
        var own = Environment.CurrentManagedThreadId;
        App.After(20_000_000, () =>
        {
            _said.Add("timer");
            // From another thread, and there it is waiting already.
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(20);
                App.Post(() =>
                {
                    _said.Add(Environment.CurrentManagedThreadId == own ? "posted" : "on the wrong thread");
                    Assert.Equal(Status.AlreadyExists, App.Run());
                    App.Stop();
                });
            });
        });
        Assert.Equal(Status.Ok, App.Run());
        Assert.Equal(["timer", "posted"], _said);
    }

    [Fact]
    public void BackgroundWorkIsWaitedForAndEndsOnTheAppsThread()
    {
        var own = Environment.CurrentManagedThreadId;
        var release = new ManualResetEventSlim();
        Assert.Equal(Status.Ok, App.RunInBackground(
            () =>
            {
                release.Wait();
                return Environment.CurrentManagedThreadId != own ? "beside it" : "in the way";
            },
            result => _said.Add(result + (Environment.CurrentManagedThreadId == own ? ", back" : ", elsewhere"))));
        App.Post(release.Set);
        Assert.Equal(Status.Ok, App.Run());
        Assert.Equal(["beside it, back"], _said);
    }

    [Fact]
    public void AfterAnAwaitAHandlerIsOnTheAppsThread()
    {
        var own = Environment.CurrentManagedThreadId;
        var before = SynchronizationContext.Current;
        async void Handle()
        {
            _said.Add(Where("begins"));
            await Task.Delay(20);
            _said.Add(Where("waited"));
            _said.Add(await Task.Run(() => Where("computed")));
            _said.Add(Where("has it"));
            // It ends beside the loop, which sleeps then.
            await Task.Delay(20).ConfigureAwait(false);
            _said.Add(Where("ends"));
        }

        App.Post(Handle);
        // No window, and nothing else: the loop goes on for as long as the handler does.
        Assert.Equal(Status.Ok, App.Run());
        Assert.Equal(["begins here", "waited here", "computed elsewhere", "has it here", "ends elsewhere"], _said);
        Assert.Same(before, SynchronizationContext.Current);

        string Where(string what) => what + (Environment.CurrentManagedThreadId == own ? " here" : " elsewhere");
    }

    [Fact]
    public void WhatAnAsyncHandlerThrowsComesOutOfTheLoop()
    {
        App.Post(async void () =>
        {
            await Task.Yield();
            throw new InvalidOperationException("from a handler");
        });
        Assert.Equal("from a handler", Assert.Throws<InvalidOperationException>(() => App.Run()).Message);
    }

    [Fact]
    public void ASignalOfAServiceCallsItsOwnHandler()
    {
        ulong heard = 0;
        var first = App.Watch(bits => heard = bits);
        var second = App.Watch(_ => _said.Add("second"));
        first.Notification.ForSignalling(out _).Signal(4);
        Turn();
        Assert.Equal(4ul, heard);
        Assert.Empty(_said);
        second.Notification.Signal(1);
        second.Close();
        Turn();
        Assert.Empty(_said);
        Assert.NotEqual(Status.Ok, second.Notification.Signal(1));

        // There is a limit, and a closed one makes room.
        var all = new List<AppSignal>();
        while (App.Watch(_ => { }) is { } more)
            all.Add(more);
        Assert.InRange(all.Count, 16, 40);
        all[3].Close();
        Assert.NotNull(App.Watch(_ => { }));

        void Turn()
        {
            App.Post(() => { });
            App.Run();
        }
    }

    [Fact]
    public void AWindowRaisesWhatHappensAndClosesWhenAsked()
    {
        var screen = new GuiWindowTests.Screen();
        _app.GrantScreen(HostIpc.Serve(new AppDisplayDispatcher(screen)));
        Assert.Equal(Status.Ok, Window.Open("one", 100, 80, out var window, WindowKind.Resizable));
        window.KeyDown += key => _said.Add("down " + key.Character + (key.IsRepeat ? " again" : ""));
        window.KeyUp += key => _said.Add("up " + key.Code);
        window.PointerMoved += at => _said.Add($"at {at.X},{at.Y}");
        window.PointerLeft += () => _said.Add("left");
        window.ButtonDown += at => _said.Add($"button {at.Button} at {at.X},{at.Y}");
        window.ButtonUp += at => _said.Add($"button {at.Button} up");
        window.WheelTurned += (x, y) => _said.Add($"wheel {x},{y}");
        window.FocusChanged += has => _said.Add("keys " + has);
        window.ResizeRequested += (width, height) => _said.Add($"size {width},{height}");
        window.Shown += () => _said.Add("shown");
        window.Painting += () => _said.Add("paint");
        window.Closed += () => _said.Add("closed");
        var refuses = true;
        window.CloseRequested += request =>
        {
            if (refuses)
                request.Cancel();
        };
        App.Post(() => _said.Add("posted"));
        screen.Tell(WindowEventKind.FocusGained);
        screen.Tell(WindowEventKind.KeyDown, character: 'a');
        screen.Tell(WindowEventKind.KeyRepeat, character: 'a');
        screen.Tell(WindowEventKind.KeyUp);
        screen.Tell(WindowEventKind.PointerMove, 5, 6);
        screen.Tell(WindowEventKind.ButtonDown, 7, 8, 2);
        screen.Tell(WindowEventKind.ButtonUp, 7, 8, 2);
        screen.Tell(WindowEventKind.Wheel, 1, -1);
        screen.Tell(WindowEventKind.PointerLeft);
        screen.Tell(WindowEventKind.ResizeWanted, 120, 90);
        screen.Tell(WindowEventKind.Shown);
        screen.Tell(WindowEventKind.CloseWanted);
        screen.Tell(WindowEventKind.FocusLost);
        _app.RunEvents();
        Assert.Equal(["keys True", "down a", "down a again", "up X", "at 5,6", "button 2 at 7,8", "button 2 up", "wheel 1,-1", "left", "size 120,90", "shown", "keys False", "posted", "paint"], _said);

        // Nothing comes after it, and a second time does nothing.
        _said.Clear();
        refuses = false;
        screen.Tell(WindowEventKind.CloseWanted);
        screen.Tell(WindowEventKind.KeyDown, character: 'b');
        _app.RunEvents();
        window.Close();
        Assert.Equal(["closed"], _said);
        Assert.Equal((true, Status.Ok, Status.PeerDied), (window.IsClosed, window.Failure, window.Show()));
        Assert.Equal(Status.Ok, App.Run());
    }

    [Fact]
    public void AWindowComesBackWhenDisplayDoesAndIsLostWhenItMayNot()
    {
        var service = HostIpc.Serve(new AppDisplayDispatcher(new GuiWindowTests.Screen()));
        _app.GrantScreen(service);
        Assert.Equal(Status.Ok, Window.Open("one", 100, 80, out var window));
        Assert.Equal(Status.Ok, window.Show());
        window.Restored += () => _said.Add("restored");
        window.Closed += () => _said.Add("closed " + window.Failure);

        // It is away for a while, and what is drawn meanwhile is not lost.
        HostIpc.Stop(service);
        _app.GrantScreen(default);
        _app.RunEvents();
        window.Pixels[0] = 5;
        Assert.Equal(Status.Ok, window.Show());
        for (var i = 0; i < 5; i++)
        {
            _app.Advance(Second);
            _app.RunEvents();
        }

        Assert.Empty(_said);
        var next = new GuiWindowTests.Screen();
        service = HostIpc.Serve(new AppDisplayDispatcher(next));
        _app.GrantScreen(service);
        _app.RestartScreen();
        App.Post(() => App.Post(App.Stop));
        App.Run();
        Assert.Equal(["restored"], _said);
        Assert.Equal((0, 0, 100, 80), next.Shown);
        Assert.Equal(1, next.Opened);

        // Gone for good: the app ends, and says why.
        HostIpc.Stop(service);
        _app.GrantScreen(default);
        for (var i = 0; i < 60; i++)
        {
            _app.Advance(Second);
            _app.RunEvents();
        }

        Assert.Equal(["restored", "closed NotFound"], _said);
        Assert.Equal(Status.NotFound, App.Run());
    }

    [Fact]
    public void ATestCanHoldBackgroundWork()
    {
        var hasBegun = false;
        _app.HoldsBackgroundWork = true;
        Assert.Equal(Status.Ok, App.RunInBackground(() => hasBegun = true, _ => _said.Add("done")));
        Thread.Sleep(20);
        _app.RunEvents();
        Assert.Equal((true, false, 0), (_app.HoldsBackgroundWork, hasBegun, _said.Count));
        _app.HoldsBackgroundWork = false;
        Assert.Equal(Status.Ok, App.Run());
        Assert.Equal((true, 1), (hasBegun, _said.Count));
    }

    [Fact]
    public void AllWindowsComeBackAtOnce()
    {
        var service = HostIpc.Serve(new AppDisplayDispatcher(new GuiWindowTests.Screen()));
        _app.GrantScreen(service);
        var windows = new List<Window>();
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(Status.Ok, Window.Open("one", 10, 10, out var window));
            window.Restored += () => _said.Add("restored");
            windows.Add(window);
        }

        HostIpc.Stop(service);
        var next = new GuiWindowTests.Screen();
        _app.GrantScreen(HostIpc.Serve(new AppDisplayDispatcher(next)));
        // From outside of the loop, and by the one in the middle: the others are at a session that is closed then.
        Assert.Equal(Status.Ok, windows[1].Show());
        _app.RunEvents();
        Assert.Equal((3, 3, 2), (next.Opened, _said.Count, _app.WindowSessions));
        Assert.All(windows, window => Assert.False(window.IsClosed));
        windows.ForEach(window => window.Close());
    }

    [Fact]
    public void AllWindowsShareOneSession()
    {
        var service = HostIpc.Serve(new AppDisplayDispatcher(new GuiWindowTests.Screen()));
        _app.GrantScreen(service);
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(Status.Ok, Window.Open("one", 10, 10, out var window));
            window.Close();
        }

        Assert.Equal(1, _app.WindowSessions);
        // One of a Display that has ended is not used again.
        HostIpc.Stop(service);
        _app.GrantScreen(HostIpc.Serve(new AppDisplayDispatcher(new GuiWindowTests.Screen())));
        Assert.Equal(Status.Ok, Window.Open("one", 10, 10, out var last));
        Assert.Equal(2, _app.WindowSessions);
        last.Close();
    }
}
