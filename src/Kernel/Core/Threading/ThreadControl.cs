using DotOS.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Sync;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Threading
{
    /// <summary>
    /// ThreadSuspend, ThreadResume, ThreadGetState and ThreadSetState (#41, plan §2 "Application API layers"): what GC
    /// suspension, signal delivery and debuggers need. Suspensions are counted. A suspended thread stops on its way back to
    /// user mode (<see cref="StopIfSuspended"/>), and its user registers, saved in the frame its last trap from user mode left
    /// at the top of its kernel stack (<see cref="KernelThread.UserFrame"/>), can then be read and written. So can those of a
    /// thread held in an exception call (<c>Ipc.ExceptionPorts</c>). Everything here is under one lock.
    /// </summary>
    internal static unsafe class ThreadControl
    {
        private const int MaxSuspensions = 0xFFFF;
        private const long StopPollNanoseconds = 1_000_000;

        /// <summary>Guards the suspension fields, and a stopped thread's frame against its own resumption.</summary>
        internal static SpinLock Lock;

        /// <summary>
        /// ThreadSuspend(thread): one more suspension. Returns once the thread has stopped, or is blocked in the kernel (it
        /// stops before it next returns to user mode), or has not started or has exited. A thread cannot suspend itself:
        /// nothing it does could resume it.
        /// </summary>
        public static Status Suspend(KernelThread self, ulong handle)
        {
            var status = Find(self, handle, out var target);
            if (status != Status.Ok)
                return status;
            if (target == self)
            {
                target.Release();
                return Status.InvalidArgument;
            }

            var state = SpinLock.Acquire(ref Lock);
            var allowed = target.SuspendCount < MaxSuspensions;
            if (allowed)
                target.SuspendCount++;
            SpinLock.Release(ref Lock, state);
            if (!allowed)
            {
                target.Release();
                return Status.InvalidArgument;
            }

            Scheduler.Kick(target);
            while (true)
            {
                // A racy look at its state is enough: whatever it does next, it stops before it runs user code again.
                state = SpinLock.Acquire(ref Lock);
                var run = target.State;
                var done = target.Stopped != 0 || run == ThreadState.Blocked || run == ThreadState.Sleeping
                    || run == ThreadState.Exited || target.StartedFlag == 0 || target.SuspendCount == 0;
                if (!done)
                    target.SuspendWaiter = self;
                SpinLock.Release(ref Lock, state);
                if (done || HalCpu.LoadAcquire(ref self.ExitRequested) != 0)
                    break;
                Scheduler.Sleep(StopPollNanoseconds);       // its stop wakes this sooner
            }

            // Never left behind: this thread may be freed before the target stops (#145).
            state = SpinLock.Acquire(ref Lock);
            if (target.SuspendWaiter == self)
                target.SuspendWaiter = null;
            SpinLock.Release(ref Lock, state);
            target.Release();
            return Status.Ok;
        }

        /// <summary>ThreadResume(thread): one suspension fewer; the thread runs again when none is left. <see cref="Status.InvalidArgument"/> with none.</summary>
        public static Status Resume(KernelThread self, ulong handle)
        {
            var status = Find(self, handle, out var target);
            if (status != Status.Ok)
                return status;
            var state = SpinLock.Acquire(ref Lock);
            var held = target.SuspendCount > 0;
            if (held)
                target.SuspendCount--;
            var wake = held && target.SuspendCount == 0 && target.Stopped != 0;
            SpinLock.Release(ref Lock, state);
            if (wake)
                Scheduler.Wake(target);
            target.Release();
            return held ? Status.Ok : Status.InvalidArgument;
        }

        /// <summary>
        /// ThreadGetState(thread, address): its <see cref="ThreadRegisters"/>, while it is stopped, or suspended while blocked
        /// or sleeping in the kernel (#43): then they are the registers it entered the kernel with, of which only the result
        /// registers can change before it returns. <see cref="Status.WouldBlock"/> otherwise.
        /// </summary>
        public static Status GetState(KernelThread self, ulong handle, ulong address)
        {
            var status = Find(self, handle, out var target);
            if (status != Status.Ok)
                return status;
            ThreadRegisters registers;
            var state = SpinLock.Acquire(ref Lock);
            var readable = IsHeld(target);
            if (readable)
                HalTrap.ReadUserRegisters(target.UserFrame, target.ThreadPointerPending ? target.PendingThreadPointer : target.UserThreadPointer, &registers);
            SpinLock.Release(ref Lock, state);
            target.Release();
            return readable ? self.Space.CopyOut((byte*)&registers, address, ThreadRegisters.Size) : Status.WouldBlock;
        }

        /// <summary>
        /// ThreadSetState(thread, address): gives a stopped thread the <see cref="ThreadRegisters"/> at
        /// <paramref name="address"/>, which must pass <see cref="UserRegisters.IsValid"/>; <see cref="Status.WouldBlock"/>
        /// while it is not stopped.
        /// </summary>
        public static Status SetState(KernelThread self, ulong handle, ulong address)
        {
            ThreadRegisters registers;
            var status = self.Space.CopyIn(address, (byte*)&registers, ThreadRegisters.Size);
            if (status != Status.Ok)
                return status;
            if (!UserRegisters.IsValid(&registers, HalMmu.UserLimit))
                return Status.InvalidArgument;
            status = Find(self, handle, out var target);
            if (status != Status.Ok)
                return status;

            var state = SpinLock.Acquire(ref Lock);
            var stopped = IsStopped(target);
            if (stopped)
            {
                // Its TLS register is taken on by the thread itself as it resumes: it may not have switched out yet.
                target.PendingThreadPointer = HalTrap.WriteUserRegisters(target.UserFrame, &registers);
                target.ThreadPointerPending = true;
            }

            SpinLock.Release(ref Lock, state);
            target.Release();
            return stopped ? Status.Ok : Status.WouldBlock;
        }

        /// <summary>
        /// At every return to user mode (the trap dispatcher, a thread's first entry), interrupts masked: while the thread is
        /// suspended and not exiting, it stops there. Its TLS register is saved first, so its state can be read.
        /// </summary>
        public static void StopIfSuspended()
        {
            var thread = Scheduler.Current;
            if (HalCpu.LoadAcquire(ref thread.SuspendCount) != 0)
            {
                thread.UserThreadPointer = HalContext.SaveUserThreadPointer(thread.UserThreadPointer);
                while (true)
                {
                    var state = SpinLock.Acquire(ref Lock);
                    var stop = thread.SuspendCount != 0 && HalCpu.LoadAcquire(ref thread.ExitRequested) == 0;
                    thread.Stopped = stop ? 1 : 0;
                    var waiter = stop ? thread.SuspendWaiter : null;
                    if (stop)
                        thread.SuspendWaiter = null;
                    if (waiter != null)
                        Scheduler.WakeWithoutSwitch(waiter);        // under the lock: the waiter takes it before it leaves
                    SpinLock.Release(ref Lock, state);
                    if (!stop)
                        break;
                    Scheduler.Block();
                }
            }

            TakePendingThreadPointer(thread);
        }

        /// <summary>
        /// A TLS register value ThreadSetState gave the running thread, made its own. The unlocked look keeps the lock off every
        /// return to user mode: the value was set while the thread was stopped, before the lock-ordered wake that resumed it.
        /// </summary>
        internal static void TakePendingThreadPointer(KernelThread thread)
        {
            if (!thread.ThreadPointerPending)
                return;
            var state = SpinLock.Acquire(ref Lock);
            var pending = thread.ThreadPointerPending;
            var value = thread.PendingThreadPointer;
            thread.ThreadPointerPending = false;
            SpinLock.Release(ref Lock, state);
            if (!pending)
                return;
            thread.UserThreadPointer = value;
            HalContext.RestoreUserThreadPointer(value);
        }

        // Suspended while blocked or sleeping in a call from user mode (#43): its frame is the one that call entered with, and
        // its TLS register was saved when it switched out. Readable, not writable: the call writes its results there.
        private static bool IsSuspendedInKernel(KernelThread target)
        {
            var run = target.State;
            return target.UserFrame != null && target.SuspendCount != 0 && (run == ThreadState.Blocked || run == ThreadState.Sleeping);
        }

        // Stopped on its way to user mode with a suspension still held, or held in an exception call; with a frame to read.
        private static bool IsStopped(KernelThread target) =>
            target.UserFrame != null
            && ((target.Stopped != 0 && target.SuspendCount != 0)
                || (target.InException && HalCpu.LoadAcquire(ref target.IpcWaiting) == (int)Ipc.IpcWait.AwaitingReply));

        /// <summary>Under <see cref="Lock"/>: whether it stays out of user mode until somebody lets it go on (#194).</summary>
        internal static bool IsHeld(KernelThread target) => IsStopped(target) || IsSuspendedInKernel(target);

        // A user thread the caller may control.
        internal static Status Find(KernelThread self, ulong handle, out KernelThread target)
        {
            target = null;
            var status = self.Process.Capabilities.Lookup(handle, ObjectType.Thread, Rights.Manage, out var found, out _, out _);
            if (status != Status.Ok)
                return status;
            target = (KernelThread)found;
            if (target.Space != null)
                return Status.Ok;
            found.Release();
            target = null;
            return Status.WrongType;
        }
    }
}
