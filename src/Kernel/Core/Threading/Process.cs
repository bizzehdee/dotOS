using System.Threading;
using DotOS.Abi;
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
        private const uint CapabilityLimit = 8192;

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

        /// <summary>
        /// What the logs call it, and its threads: "process" until its creator names it (#125, <c>ProcessSetName</c>), which
        /// it does before it makes any thread, so every thread made from then on carries the name.
        /// </summary>
        public string Name { get; private set; }

        /// <summary>For ProcessSetName (#125): renames it while no thread of it exists; false once one does.</summary>
        public bool TryRename(string name)
        {
            if (_threads != null)
                return false;
            Name = name;
            return true;
        }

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
            if (quota.Group != null)
                quota.Group.HomeNode = HomeNodes.IdOf(Space.HomeNode);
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
        private bool _killed;
        private KernelThread _threads;
        private ulong _lastThreadNumber;
        internal Process NextDead;

        // The reaper's list of processes being killed (#40).
        internal Process NextKilled;

        /// <summary>The exception port its threads without one of their own use (#41), and that capability's badge; under ExceptionPorts' lock.</summary>
        internal Ipc.Endpoint ExceptionPort;
        internal ulong ExceptionBadge;

        /// <summary>Set (to 1) once the reaper has reclaimed it.</summary>
        internal int Ended;

        /// <summary>Makes <paramref name="thread"/> one of its threads, holding a reference on it for as long as the thread lives.</summary>
        public void Adopt(KernelThread thread)
        {
            AddReference();
            thread.Process = this;
            MainThread ??= thread;
            var state = SpinLock.Acquire(ref _lifeLock);
            thread.ProcessNumber = ++_lastThreadNumber;
            thread.ProcessNext = _threads;
            if (_threads != null)
                _threads.ProcessPrevious = thread;
            _threads = thread;
            SpinLock.Release(ref _lifeLock, state);
        }

        /// <summary>Takes a thread that is being freed off its list (#40).</summary>
        internal void Forget(KernelThread thread)
        {
            var state = SpinLock.Acquire(ref _lifeLock);
            if (thread.ProcessPrevious != null)
                thread.ProcessPrevious.ProcessNext = thread.ProcessNext;
            else if (_threads == thread)
                _threads = thread.ProcessNext;
            if (thread.ProcessNext != null)
                thread.ProcessNext.ProcessPrevious = thread.ProcessPrevious;
            thread.ProcessNext = null;
            thread.ProcessPrevious = null;
            SpinLock.Release(ref _lifeLock, state);
        }

        /// <summary>
        /// Ends it (#40): <paramref name="record"/> becomes its exit record unless one was set, no thread of it starts any more,
        /// every thread is asked to exit, and the process reaper ends each one's wait (<see cref="EndWaits"/>). Once only.
        /// </summary>
        public void Kill(in ProcessExit record)
        {
            var state = SpinLock.Acquire(ref _lifeLock);
            var first = !_killed && !_dying;
            _killed = true;
            if (first && Exit.End == ProcessEnd.Running)
                Exit = record;
            for (var thread = _threads; first && thread != null; thread = thread.ProcessNext)
                Scheduler.RequestExit(thread);
            SpinLock.Release(ref _lifeLock, state);
            if (first)
                ProcessReaper.Kill(this);
        }

        /// <summary>Whether its last thread has gone.</summary>
        public bool IsDying
        {
            get
            {
                var state = SpinLock.Acquire(ref _lifeLock);
                var dying = _dying;
                SpinLock.Release(ref _lifeLock, state);
                return dying;
            }
        }

        /// <summary>
        /// From the process reaper, after <see cref="Kill"/>: wakes each thread, so that one queued on an endpoint or a
        /// notification takes itself off and one waiting on a futex or suspended leaves, and ends each wait for a reply
        /// (<see cref="Scheduler.Abandon"/>). Called again until the last
        /// thread has gone. Each thread is held by a reference while it is looked at, which keeps it on the list.
        /// </summary>
        internal void EndWaits()
        {
            var state = SpinLock.Acquire(ref _lifeLock);
            var thread = FirstAlive(_threads);
            SpinLock.Release(ref _lifeLock, state);
            while (thread != null)
            {
                // Every other wait (an endpoint's or a notification's queue, a futex, a suspension, #41) loops on its own
                // condition and checks for the exit, so a wake is all it needs, and a stray one is harmless.
                if (HalCpu.LoadAcquire(ref thread.IpcWaiting) == (int)Ipc.IpcWait.AwaitingReply)
                    Scheduler.Abandon(thread);
                else
                    Scheduler.Wake(thread);

                state = SpinLock.Acquire(ref _lifeLock);
                var next = FirstAlive(thread.ProcessNext);
                SpinLock.Release(ref _lifeLock, state);
                thread.Release();
                thread = next;
            }
        }

        // Under _lifeLock: `thread`, or the first after it on the list that is not being freed, with a reference taken. One
        // whose last reference has just gone is still on the list until it forgets itself.
        private static KernelThread FirstAlive(KernelThread thread)
        {
            while (thread != null && !thread.TryAddReference())
                thread = thread.ProcessNext;
            return thread;
        }

        /// <summary>
        /// The thread with the lowest <see cref="KernelThread.ProcessNumber"/> above <paramref name="after"/> that has started
        /// and not exited, with a reference taken, or null (#61: ProcessThread).
        /// </summary>
        internal KernelThread ReferenceThreadAfter(ulong after)
        {
            var state = SpinLock.Acquire(ref _lifeLock);
            KernelThread found;
            do
            {
                found = null;
                for (var thread = _threads; thread != null; thread = thread.ProcessNext)
                {
                    // The newest is first, so the last match is the lowest.
                    if (thread.ProcessNumber > after && thread.StartedFlag != 0 && thread.State != ThreadState.Exited && thread.References > 0)
                        found = thread;
                }
            }
            while (found != null && !found.TryAddReference());      // it went just now: look again without it

            SpinLock.Release(ref _lifeLock, state);
            return found;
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
            var allowed = !_dying && !_killed;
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
            Ipc.ExceptionPorts.Forget(this);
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
        protected override unsafe void Unreferenced()
        {
            CloseAllCapabilities();
            if (IoBitmap != null)
            {
                var first = (ulong)IoBitmap - PhysicalMemory.DirectMapOffset;
                for (ulong offset = 0; offset < IoBitmapBytes; offset += PhysAddr.FrameSize)
                    PhysicalMemory.Free(new PhysAddr(first + offset));
                IoBitmap = null;
            }

            if (!Space.IsDestroyed)
                Space.Destroy();
            _supervisor?.Release();
            ExceptionPort?.Release();
            Quota?.Die();
            Quota?.Release();
            Capabilities.Free();
            Space.Release();
            Kernel.Free(this);
        }

        // Its x86 I/O permission bitmap (#54): 8 KiB, a set bit closing a port; null until a port range is first granted.
        // The key changes with every change, so a CPU knows when the copy in its TSS is stale.
        private const ulong IoBitmapBytes = 8192;
        private SpinLock _ioLock;
        private static long s_ioGeneration;

        internal unsafe byte* IoBitmap;
        internal ulong IoBitmapKey;

        /// <summary>
        /// Opens or closes ports [first, first + count) (#54). False when no frames are left for the bitmap. The CPU running
        /// the caller takes the change at once. Others take an opening at this process's next switch onto them, and a
        /// closing before this returns: a TLB shootdown for its address space, whose every target reloads its current
        /// process's bitmap (<see cref="TlbShootdown.Serve"/>), so a thread spinning in user mode loses the ports too. No
        /// lock may be held.
        /// </summary>
        public unsafe bool SetPortAccess(ushort first, uint count, bool open)
        {
            if (IoBitmap == null && open)
            {
                if (!PhysicalMemory.TryAllocateContiguous(IoBitmapBytes / PhysAddr.FrameSize, 1, out var frames))
                    return false;
                var bitmap = (byte*)PhysicalMemory.Map(frames);
                for (ulong i = 0; i < IoBitmapBytes; i++)
                    bitmap[i] = 0xFF;
                var state = SpinLock.Acquire(ref _ioLock);
                if (IoBitmap == null)
                {
                    IoBitmap = bitmap;
                    bitmap = null;
                }

                SpinLock.Release(ref _ioLock, state);
                if (bitmap != null)
                {
                    PhysicalMemory.Free(new PhysAddr((ulong)bitmap - PhysicalMemory.DirectMapOffset));
                    PhysicalMemory.Free(new PhysAddr((ulong)bitmap - PhysicalMemory.DirectMapOffset + PhysAddr.FrameSize));
                }
            }

            if (IoBitmap == null)
                return true;
            var held = SpinLock.Acquire(ref _ioLock);
            for (var port = (uint)first; port < (uint)first + count; port++)
            {
                if (open)
                    IoBitmap[port >> 3] &= (byte)~(1 << (int)(port & 7));
                else
                    IoBitmap[port >> 3] |= (byte)(1 << (int)(port & 7));
            }

            IoBitmapKey = ((ulong)Id << 32) | (uint)Interlocked.Add(ref s_ioGeneration, 1);
            SpinLock.Release(ref _ioLock, held);
            if (Scheduler.Current?.Process == this)
                HalCpu.SetIoPermissions(IoBitmap, IoBitmapKey);
            if (!open)
                TlbShootdown.InvalidateAsid(Space.Asid);
            return true;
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
