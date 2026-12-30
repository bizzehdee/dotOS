using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Init
{
    /// <summary>
    /// The system's programs with windows (#99, <see cref="SystemPrograms"/>). Each is started when the desktop asks for it, unless it runs, and is not started again when it
    /// ends: the person closed it, or opens it again. Those with the same bit are started one after the other, as many as there are.
    /// </summary>
    internal sealed class OnDemand
    {
        private readonly ProcessServiceProxy _process;
        private readonly Notification _wanted;
        private readonly List<Entry> _entries = new List<Entry>();
        private Lock _lock = new Lock();
        private bool _isStopping;                   // under the lock, as each Run

        /// <param name="wanted">Of which the desktop has a copy to signal.</param>
        public OnDemand(ProcessServiceProxy process, Notification wanted)
        {
            _process = process;
            _wanted = wanted;
        }

        /// <summary>Before <see cref="Begin"/>.</summary>
        public void Add(ulong bit, Func<ServiceRunInfo> start) => _entries.Add(new Entry(bit, start));

        public void Begin() => Thread.Start(Loop);

        /// <summary>Ends those that run, and starts none any more.</summary>
        public void End()
        {
            _lock.Enter();
            _isStopping = true;
            foreach (var entry in _entries)
            {
                if (entry.Run != null)
                    _process.Kill(entry.Run.Id);
            }

            _lock.Exit();
            var deadline = Clock.MonotonicNanoseconds + Supervised.StopWaitNanoseconds;
            while (IsAnyRunning() && Clock.MonotonicNanoseconds < deadline)
                Thread.Sleep(10);
        }

        private bool IsAnyRunning()
        {
            _lock.Enter();
            var isAny = false;
            foreach (var entry in _entries)
                isAny |= entry.Run != null;
            _lock.Exit();
            return isAny;
        }

        private void Loop()
        {
            while (_wanted.Wait(out var bits) == Status.Ok)
            {
                foreach (var entry in _entries)
                {
                    // One at a time of those that share a bit.
                    if ((bits & entry.Bit) != 0 && Start(entry))
                        bits &= ~entry.Bit;
                }
            }
        }

        private bool Start(Entry entry)
        {
            _lock.Enter();
            var isStarting = !_isStopping && entry.Run == null;
            if (isStarting)
                entry.Run = entry.Start();
            isStarting &= entry.Run != null;
            _lock.Exit();
            if (isStarting && Thread.Start(() => Watch(entry)) == null)
                Watch(entry);
            return isStarting;
        }

        private void Watch(Entry entry)
        {
            var run = entry.Run;
            var code = Supervised.WaitForEnd(_process, run, out var fault);
            run.WhenOver?.Invoke();
            _lock.Enter();
            entry.Run = null;
            var isExpected = _isStopping || code == 0;
            _lock.Exit();
            if (isExpected)
                return;
            Debug.Print(run.Name + " ended unexpectedly");
            SystemLog.CrashReport(run.Name, fault);
        }

        private sealed class Entry
        {
            public Entry(ulong bit, Func<ServiceRunInfo> start)
            {
                Bit = bit;
                Start = start;
            }

            public ulong Bit { get; }

            public Func<ServiceRunInfo> Start { get; }

            public ServiceRunInfo Run { get; set; }
        }
    }
}
