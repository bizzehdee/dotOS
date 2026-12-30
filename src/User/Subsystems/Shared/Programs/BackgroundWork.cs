#nullable enable
using System;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Subsystems
{
    /// <summary>What takes long, beside a window that goes on: one thing at a time. The window's thread waits for the notification and takes what it gave.</summary>
    internal sealed class BackgroundWork
    {
        private const ulong DoneBit = 1 << 11;              // none of IAppDisplay's, as the window has the same notification

        private readonly Notification _changed;
        private readonly Lock _lock = new Lock();
        private string? _result;                            // under the lock

        public BackgroundWork(Notification changed) => _changed = changed;

        /// <summary>From <see cref="Start"/> until <see cref="TryTake"/> gave what came of it.</summary>
        public bool IsBusy { get; private set; }

        public void Start(Func<string> work)
        {
            IsBusy = true;
            if (Thread.Start(() => Finish(work())) == null)
                Finish("There is no memory for that now.");
        }

        public bool TryTake(out string result)
        {
            _lock.Enter();
            var found = _result;
            _result = null;
            _lock.Exit();
            result = found ?? string.Empty;
            IsBusy &= found == null;
            return found != null;
        }

        private void Finish(string result)
        {
            _lock.Enter();
            _result = result;
            _lock.Exit();
            _changed.Signal(DoneBit);
        }
    }
}
