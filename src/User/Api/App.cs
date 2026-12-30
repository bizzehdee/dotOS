using System;
using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Api
{
    /// <summary>
    /// The app as a whole (#218). <see cref="Run"/> waits for what happens and raises the events for it: those of windows, timers, posted actions, finished background work and
    /// signals of services. All of them run on the thread that called it, one after the other, so nothing they share needs a lock. An app that has nothing to do sleeps.
    /// </summary>
    public static class App
    {
        /// <summary>
        /// Until the last window has closed and background work is done, or <see cref="Stop"/>. Ok, or why the last window was lost, as when the owner took the permission away.
        /// </summary>
        public static Status Run() => AppPlatform.Loop.Run();

        /// <summary><see cref="Run"/> returns after the event that is being handled.</summary>
        public static void Stop() => AppPlatform.Loop.Stop();

        /// <summary>For something that waits for work without a window: only <see cref="Stop"/> ends <see cref="Run"/> then.</summary>
        public static bool RunsWithoutWindows
        {
            get => AppPlatform.Loop.RunsWithoutWindows;
            set => AppPlatform.Loop.RunsWithoutWindows = value;
        }

        /// <summary>Runs <paramref name="action"/> on the app's thread, soon. From any thread.</summary>
        public static void Post(Action action) => AppPlatform.Loop.Post(action);

        /// <summary>Once, after that time. Timers alone do not keep the app running.</summary>
        public static AppTimer After(ulong nanoseconds, Action action) => AppPlatform.Loop.AddTimer(nanoseconds, 0, action);

        /// <summary>Each time that this much has passed. When the app is late it is called once, not once for each time that it missed.</summary>
        public static AppTimer Every(ulong nanoseconds, Action action) => AppPlatform.Loop.AddTimer(nanoseconds, nanoseconds, action);

        /// <summary>
        /// Runs <paramref name="work"/> on a thread of its own, then <paramref name="done"/> with its result on the app's. <paramref name="work"/> must not touch a window.
        /// <see cref="Status.QuotaExceeded"/> when there is no memory for a thread; then neither runs.
        /// </summary>
        public static Status RunInBackground<T>(Func<T> work, Action<T> done)
        {
            if (work == null || done == null)
                return Status.InvalidArgument;
            var loop = AppPlatform.Loop;
            return loop.StartWork(() =>
            {
                var result = work();
                return () => done(result);
            });
        }

        /// <summary>
        /// For a service that signals a notification: give it <see cref="AppSignal.Notification"/>, and <paramref name="signalled"/> runs after it signalled, with the bits that
        /// it set. Bits that another service set at the same time can be among them. Null when there are too many. For sockets there is
        /// <see cref="SocketSignal.Create(Action, out SocketSignal)"/>.
        /// </summary>
        public static AppSignal Watch(Action<ulong> signalled) => AppPlatform.Loop.Watch(signalled);
    }

    /// <summary>What <see cref="App.After"/> and <see cref="App.Every"/> give.</summary>
    public sealed class AppTimer
    {
        internal AppTimer(ulong due, ulong interval, Action action)
        {
            Due = due;
            Interval = interval;
            Action = action;
        }

        internal ulong Due { get; set; }

        /// <summary>0 for one that runs once.</summary>
        internal ulong Interval { get; }

        internal Action Action { get; }

        internal bool IsOver { get; private set; }

        /// <summary>It is not called any more. On the app's thread.</summary>
        public void Cancel() => IsOver = true;
    }

    /// <summary>What <see cref="App.Watch"/> gives.</summary>
    public sealed class AppSignal
    {
        private readonly EventLoop _loop;

        internal AppSignal(EventLoop loop, ulong bit, Notification notification, Action<ulong> signalled)
        {
            _loop = loop;
            Bit = bit;
            Notification = notification;
            Signalled = signalled;
        }

        /// <summary>To signal, not to wait for: what a service gets a copy of.</summary>
        public Notification Notification { get; }

        internal ulong Bit { get; }

        internal Action<ulong> Signalled { get; }

        public void Close() => _loop.Unwatch(this);
    }
}
