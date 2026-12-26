#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Subsystems
{
    /// <summary>
    /// The one thread of a subsystem that waits for the disk (#78), so that its clients never do: the disk's own drivers are among them. It works
    /// whenever there is something to do, and again after a while when the volume is not there or an attempt failed.
    /// </summary>
    internal sealed class DiskThread
    {
        private const ulong WorkBit = 1;
        private const ulong DoneBit = 1;
        private const ulong Second = 1_000_000_000;
        private const ulong FirstRetry = Second / 2;
        private const ulong LastRetry = 8 * Second;

        private readonly OpenedDirectory _directory;
        private readonly Func<OpenedDirectory, Status> _work;
        private readonly Func<bool> _hasWork;
        private readonly ulong _idle;
        private readonly Notification _wake;
        private readonly List<Notification> _waiting = new List<Notification>();
        private Lock _lock = new Lock();
        private bool _isFinishing;

        /// <param name="files">The capability to the subsystem's own directory.</param>
        /// <param name="work">All that there is to do, in the directory it is given.</param>
        /// <param name="hasWork">Whether there is any.</param>
        /// <param name="idleNanoseconds">How long it takes at most until work that nobody woke it for is done.</param>
        public DiskThread(Endpoint files, Func<OpenedDirectory, Status> work, Func<bool> hasWork, ulong idleNanoseconds)
        {
            _directory = new OpenedDirectory(files);
            _work = work;
            _hasWork = hasWork;
            _idle = idleNanoseconds;
            _wake = Notification.Create(out _);
        }

        public void Start() => Thread.Start(Run);

        public void Wake() => _wake.Signal(WorkBit);

        /// <summary>
        /// Signals bit 1 of <paramref name="done"/> when all that there is now is on disk, or cannot be brought there. After that nothing more is
        /// written: the volume is about to be flushed for the last time, which is logged too.
        /// </summary>
        public void Finish(Notification done)
        {
            _lock.Enter();
            _isFinishing = true;
            _waiting.Add(done);
            _lock.Exit();
            Wake();
        }

        // In a session of its own, which ends when the volume goes.
        private Status Attempt()
        {
            if (!_hasWork())
                return Status.Ok;
            var status = _directory.OpenDirectory(string.Empty, FileRights.Read | FileRights.Write, out var session);
            if (status != Status.Ok)
                return status;
            status = _work(session);
            session.Close();
            return status;
        }

        private void Run()
        {
            var retry = FirstRetry;
            while (true)
            {
                _lock.Enter();
                var isLast = _isFinishing;
                var waiting = _waiting.ToArray();
                _waiting.Clear();
                _lock.Exit();
                var status = Attempt();
                foreach (var each in waiting)
                {
                    each.Signal(DoneBit);
                    each.Close();
                }

                if (isLast)
                    return;

                _wake.Wait(status == Status.Ok ? _idle : retry, out _);
                retry = status == Status.Ok ? FirstRetry : retry < LastRetry ? retry * 2 : LastRetry;
            }
        }
    }
}
