using System;
using System.Collections.Generic;
using System.Threading;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Api
{
    /// <summary>What <see cref="App"/> does (#218): everything that can happen to an app signals one notification, and one thread takes it from there.</summary>
    internal sealed class EventLoop
    {
        // The low half is for what services signal by themselves; the bits of AppSignals come after that.
        private const int FirstSignal = 32;
        private const int LastSignal = 61;
        private const ulong ServiceBits = (1UL << FirstSignal) - 1;
        private const ulong PostedBit = 1UL << 62;
        private const ulong AtOnce = 1;

        private readonly Func<ulong> _clock;
        private readonly List<Window> _windows = new List<Window>();
        private readonly List<AppSignal> _signals = new List<AppSignal>();
        private Lock _lock = new Lock();
        private List<Action> _posted = new List<Action>();             // under the lock, as the next two
        private List<AppTimer> _timers = new List<AppTimer>();
        private int _working;
        private Notification _changed;
        private AppDisplayProxy _display;                               // one session for all windows
        private Endpoint _session;
        private Action<Endpoint, string> _picked;                       // waits for what the person picks
        private Status _failure;
        private bool _isRunning;
        private bool _isStopped;

        private readonly LoopContext _context;

        public EventLoop(Func<ulong> clock)
        {
            _clock = clock;
            _context = new LoopContext(this);
        }

        public bool RunsWithoutWindows { get; set; }

        public Status Run()
        {
            if (_isRunning)
                return Status.AlreadyExists;
            var status = Prepare();
            if (status != Status.Ok)
                return status;
            _isRunning = true;
            // What happened before this is there already.
            _changed.Poll(out var before);
            Turn(before);
            while (!_isStopped && HasMore())
            {
                Wait(out var bits);
                Turn(bits);
            }

            _isRunning = _isStopped = false;
            return _failure;
        }

        public void Stop() => _isStopped = true;

        public void Post(Action action)
        {
            if (action == null || Prepare() != Status.Ok)
                return;
            _lock.Enter();
            _posted.Add(action);
            _lock.Exit();
            _changed.Signal(PostedBit);
        }

        public AppTimer AddTimer(ulong nanoseconds, ulong interval, Action action)
        {
            var now = _clock();
            var timer = new AppTimer(nanoseconds > ulong.MaxValue - now ? ulong.MaxValue : now + nanoseconds, interval, action);
            _lock.Enter();
            _timers.Add(timer);
            _lock.Exit();
            // The one that waits may be waiting for a later one.
            if (Prepare() == Status.Ok)
                _changed.Signal(PostedBit);
            return timer;
        }

        /// <param name="work">On another thread. What it gives runs on this one.</param>
        public Status StartWork(Func<Action> work)
        {
            var status = Prepare();
            if (status != Status.Ok)
                return status;
            Count(1);
            var isStarted = AppPlatform.StartThread(() =>
            {
                var done = work();
                Post(() =>
                {
                    Count(-1);
                    done();
                });
            });
            if (isStarted)
                return Status.Ok;
            Count(-1);
            return Status.QuotaExceeded;
        }

        public AppSignal Watch(Action<ulong> signalled)
        {
            if (signalled == null || Prepare() != Status.Ok)
                return null;
            for (var i = FirstSignal; i <= LastSignal; i++)
            {
                var isFree = true;
                foreach (var each in _signals)
                    isFree &= each.Bit != 1UL << i;
                if (!isFree)
                    continue;
                var notification = _changed.ForSignalling(1UL << i, out var status);
                if (status != Status.Ok)
                    return null;
                var signal = new AppSignal(this, 1UL << i, notification, signalled);
                _signals.Add(signal);
                return signal;
            }

            return null;
        }

        public void Unwatch(AppSignal signal)
        {
            if (_signals.Remove(signal))
                signal.Notification.Close();
        }

        public void Add(Window window)
        {
            _failure = Status.Ok;
            _windows.Add(window);
        }

        /// <param name="failure">Why it was lost; Ok for one that was closed.</param>
        public void Remove(Window window, Status failure)
        {
            if (_windows.Remove(window) && _windows.Count == 0)
                _failure = failure;
        }

        /// <summary>The app's session at Display, and a notification for a window there, which the caller closes. <see cref="Status.WouldBlock"/> while there is no screen yet.</summary>
        /// <param name="lost">The session that does not work any more, for another one; null at first.</param>
        public Status Connect(IAppDisplay lost, out AppDisplayProxy display, out Notification changed)
        {
            display = null;
            changed = default;
            var status = Prepare();
            if (status != Status.Ok)
                return status;
            changed = _changed.ForSignalling(out status);
            if (status == Status.Ok && (_display == null || _display == lost))
            {
                status = NativeApi.Gui(changed, out var session);
                if (status == Status.Ok)
                {
                    // The other windows are at the old one too, and open again with the next turn.
                    if (_display != null)
                    {
                        foreach (var window in _windows)
                            window.LoseSession();
                        _changed.Signal(IAppDisplay.EventBit);
                    }

                    if (_session.IsValid && _session.Handle != session.Handle)
                        _session.Close();
                    _session = session;
                    _display = new AppDisplayProxy(session);
                }
            }

            if (status == Status.Ok)
                display = _display;
            else if (changed.IsValid)
                changed.Close();
            return status;
        }

        /// <summary>As <see cref="Window.PickFile"/>.</summary>
        public Status Pick(PickKind kind, string name, Action<Endpoint, string> picked)
        {
            if (picked == null)
                return Status.InvalidArgument;
            if (_picked != null)
                return Status.AlreadyExists;
            var status = Prepare();
            if (status == Status.Ok)
                status = NativeApi.PickFile(kind, name, _changed);
            if (status == Status.Ok)
                _picked = picked;
            return status;
        }

        /// <summary>Deals with all that happened, then lets the windows show what is new. The host tests call it instead of <see cref="Run"/>.</summary>
        public void Turn(ulong bits)
        {
            var before = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(_context);
            try
            {
                TurnInContext(bits);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(before);
            }
        }

        private void TurnInContext(ulong bits)
        {
            if ((bits & (IAppDisplay.EventBit | INativeApi.ReturnedBit)) != 0)
            {
                foreach (var window in _windows.ToArray())
                {
                    if (!_isStopped)
                        window.TakeEvents();
                }
            }

            if ((bits & (IPicker.DoneBit | INativeApi.ReturnedBit)) != 0)
                TakePicked();
            foreach (var signal in _signals.ToArray())
            {
                if ((bits & signal.Bit) != 0 && !_isStopped && _signals.Contains(signal))
                    signal.Signalled(bits & ServiceBits);
            }

            RunPosted();
            RunTimers();
            foreach (var window in _windows.ToArray())
            {
                if (!_isStopped)
                    window.Paint();
            }
        }

        // For the next timer, or for as long as it takes.
        private void Wait(out ulong bits)
        {
            var next = ulong.MaxValue;
            _lock.Enter();
            foreach (var timer in _timers)
                next = timer.IsOver ? next : Math.Min(next, timer.Due);
            _lock.Exit();
            var now = _clock();
            _changed.Wait(next == ulong.MaxValue ? 0 : next <= now ? AtOnce : next - now, out bits);
        }

        private bool HasMore()
        {
            _lock.Enter();
            var hasMore = _posted.Count != 0 || _working != 0;
            _lock.Exit();
            return hasMore || RunsWithoutWindows || _windows.Count != 0;
        }

        private void Count(int change)
        {
            _lock.Enter();
            _working += change;
            _lock.Exit();
        }

        // Those that were there at first. What they post comes after the next look at the windows.
        private void RunPosted()
        {
            _lock.Enter();
            var posted = _posted;
            if (posted.Count != 0)
                _posted = new List<Action>();
            _lock.Exit();
            for (var i = 0; i < posted.Count; i++)
            {
                if (!_isStopped)
                    posted[i]();
            }
        }

        // The earliest first, and each at most once.
        private void RunTimers()
        {
            var now = _clock();
            List<AppTimer> due = null;
            _lock.Enter();
            for (var i = _timers.Count - 1; i >= 0; i--)
            {
                var timer = _timers[i];
                if (!timer.IsOver && timer.Due > now)
                    continue;
                _timers.RemoveAt(i);
                if (timer.IsOver)
                    continue;
                due ??= new List<AppTimer>();
                due.Add(timer);
            }

            _lock.Exit();
            if (due == null)
                return;
            due.Reverse();
            while (due.Count != 0 && !_isStopped)
            {
                var first = 0;
                for (var i = 1; i < due.Count; i++)
                    first = due[i].Due < due[first].Due ? i : first;
                var timer = due[first];
                due.RemoveAt(first);
                if (timer.IsOver)
                    continue;
                if (timer.Interval != 0)
                {
                    var next = timer.Due + timer.Interval;
                    timer.Due = next > now ? next : now + timer.Interval;
                    _lock.Enter();
                    _timers.Add(timer);
                    _lock.Exit();
                }

                timer.Action();
            }
        }

        private void TakePicked()
        {
            if (_picked == null || _isStopped)
                return;
            var status = NativeApi.Picked(out var session, out var name);
            if (status == Status.WouldBlock)
                return;
            // Before the call, which may ask for another.
            var picked = _picked;
            _picked = null;
            picked(session, name);
        }

        private Status Prepare()
        {
            _lock.Enter();
            var status = Status.Ok;
            if (!_changed.IsValid)
                _changed = Notification.Create(out status);
            _lock.Exit();
            return status;
        }

        /// <summary>Brings the rest of an <c>async</c> method back to the app's thread, and keeps the loop going while an <c>async void</c> one is not done (#231).</summary>
        private sealed class LoopContext : SynchronizationContext
        {
            private readonly EventLoop _loop;

            public LoopContext(EventLoop loop) => _loop = loop;

            public override void Post(SendOrPostCallback d, object state) => _loop.Post(() => d(state));

            public override void OperationStarted() => _loop.Count(1);

            // It may end on another thread while the loop sleeps.
            public override void OperationCompleted() => _loop.Post(() => _loop.Count(-1));
        }
    }
}
