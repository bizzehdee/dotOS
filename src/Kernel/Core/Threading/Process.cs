using System.Threading;
using DotKernel.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Mm;
using DotKernel.Core.Sync;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Threading
{
    /// <summary>
    /// A process (#30): an id, a name, its address space and its threads. Its frames belong to
    /// <c>FrameOwner.Process(Id)</c> and to nothing else (P4). In M6 the kernel creates only Init's; #31 adds how a
    /// process ends and is reported, and M7 the rest (capabilities, supervision).
    /// </summary>
    internal sealed class Process : KernelObject
    {
        private const uint InitialCapabilitySlots = 16;
        private const uint CapabilityLimit = 4096;

        // Ids from 100: the user tests' address spaces use small owner numbers of their own.
        private static int s_lastId = 99;

        [KernelAllocates]
        private Process(uint id, string name, AddressSpace space)
        {
            Id = id;
            Name = name;
            Space = space;
            Capabilities = new CapabilityTable(InitialCapabilitySlots, CapabilityLimit);
        }

        public override ObjectType Type => ObjectType.Process;

        /// <summary>Its capabilities (#33): the only authority it has (plan P1).</summary>
        public CapabilityTable Capabilities { get; }

        public uint Id { get; }

        public string Name { get; }

        public AddressSpace Space { get; }

        /// <summary>Its quota (#38): what it and its address space may consume, carved from its creator's or a root.</summary>
        public Quota Quota { get; private set; }

        /// <summary>The scheduling group its threads run in, whose weight is its CPU quota (#38).</summary>
        public Sched.SchedGroup Group => Quota?.Group;

        /// <summary>Makes <paramref name="quota"/> (whose reference it takes over) its own and its address space's. Before anything is mapped.</summary>
        public void AttachQuota(Quota quota)
        {
            Quota = quota;
            Space.AttachQuota(quota);
        }

        /// <summary>The first thread it adopted.</summary>
        public KernelThread MainThread { get; internal set; }

        /// <summary>How it ended, for its supervisor (#31); <see cref="ProcessEnd.Running"/> until then.</summary>
        public ProcessExit Exit { get; internal set; }

        // Lifetime (#115), under _lifeLock: threads started and not yet gone; whether one ever started; whether the last has
        // gone (no thread may start after); its main thread's exit code; the supervisor notification and bits signalled when it
        // ends; the kernel thread waiting for it (UserProgram); the reaper's queue link.
        private SpinLock _lifeLock;
        private int _liveThreads;
        private bool _everStarted;
        private bool _dying;
        private ulong _mainExitCode;
        private Ipc.Notification _supervisor;
        private ulong _supervisorBits;
        private KernelThread _waiter;
        internal Process NextDead;

        /// <summary>Set (to 1) once the reaper has reclaimed it.</summary>
        internal int Ended;

        /// <summary>Makes <paramref name="thread"/> one of its threads, holding a reference on it for as long as the thread lives.</summary>
        public void Adopt(KernelThread thread)
        {
            AddReference();
            thread.Process = this;
            MainThread ??= thread;
        }

        /// <summary>
        /// Signals <paramref name="bits"/> on <paramref name="notification"/> when it ends (#115); takes a reference on it.
        /// Only before its first thread starts.
        /// </summary>
        public void Supervise(Ipc.Notification notification, ulong bits)
        {
            notification.AddReference();
            _supervisor = notification;
            _supervisorBits = bits;
        }

        // From Scheduler.Start: false, counting nothing, once its last thread has gone. The first start takes the reference
        // it holds while alive, which Reclaim gives back.
        internal bool TryThreadStarted()
        {
            var state = SpinLock.Acquire(ref _lifeLock);
            var allowed = !_dying;
            if (allowed)
            {
                if (!_everStarted)
                    AddReference();
                _everStarted = true;
                _liveThreads++;
            }

            SpinLock.Release(ref _lifeLock, state);
            return allowed;
        }

        // From FinishSwitch, after the thread's CPU switched away from its space: the last one hands it to the reaper.
        internal void ThreadEnded(KernelThread thread)
        {
            var state = SpinLock.Acquire(ref _lifeLock);
            if (thread == MainThread)
                _mainExitCode = thread.ExitCode;      // the process's code, whichever thread ends last
            var last = --_liveThreads == 0;
            if (last)
                _dying = true;
            SpinLock.Release(ref _lifeLock, state);
            if (last)
                ProcessReaper.Enqueue(this);
        }

        /// <summary>From the reaper: its capabilities, then its address space, then the record, the supervisor and any waiter.</summary>
        internal void Reclaim()
        {
            CloseAllCapabilities();
            Space.Destroy();
            Quota?.Die();
            if (Exit.End == ProcessEnd.Running)
                Exit = new ProcessExit(ProcessEnd.Exited, _mainExitCode, default);

            var state = SpinLock.Acquire(ref _lifeLock);
            Ended = 1;
            var waiter = _waiter;
            var supervisor = _supervisor;
            _supervisor = null;
            SpinLock.Release(ref _lifeLock, state);
            if (supervisor != null)
            {
                supervisor.Signal(_supervisorBits);
                supervisor.Release();
            }

            if (waiter != null)
                Scheduler.Wake(waiter);
            Release();      // the reference it held while alive
        }

        /// <summary>Waits until the reaper has reclaimed it (a kernel thread: UserProgram). Its caller holds a reference.</summary>
        internal void WaitUntilEnded()
        {
            while (true)
            {
                var state = SpinLock.Acquire(ref _lifeLock);
                var ended = Ended != 0;
                if (!ended)
                    _waiter = Scheduler.Current;
                SpinLock.Release(ref _lifeLock, state);
                if (ended)
                    return;
                Scheduler.Block();
            }
        }

        public bool HasEnded => HalCpu.LoadAcquire(ref Ended) != 0;

        /// <summary>A process with an empty address space, or null when no frame is left for its root.</summary>
        // The last reference frees it and what it owns: its table and its (destroyed) address space object.
        // When no thread ever started (#115), nothing reclaimed it: that is done here. Always with no lock held: its last
        // reference goes in a syscall, the reaper or a kernel thread, never in the switch path. Its table was sealed when it
        // was closed, so the second close finds nothing.
        protected override void Unreferenced()
        {
            CloseAllCapabilities();
            if (!Space.IsDestroyed)
                Space.Destroy();
            _supervisor?.Release();
            Quota?.Die();
            Quota?.Release();
            Capabilities.Free();
            Space.Release();
            Kernel.Free(this);
        }

        /// <summary>Closes every capability it holds, giving back each object's reference (#33, #34). Once it has no threads left.</summary>
        public void CloseAllCapabilities() => CapabilityTree.CloseAll(Capabilities);

        /// <summary>Puts a new capability to <paramref name="target"/>, with no parent, in its table.</summary>
        [KernelAllocates]
        public Status Grant(KernelObject target, Rights rights, out ulong handle) =>
            CapabilityTree.Grant(Capabilities, target, rights, 0, out handle);

        [KernelAllocates]
        public static Process TryCreate(string name)
        {
            var id = (uint)Interlocked.Add(ref s_lastId, 1);
            var space = AddressSpace.TryCreate(id);
            return space == null ? null : new Process(id, name, space);
        }
    }
}
