using DotOS.Abi;
using DotKernel.Core.Sync;
using DotKernel.Core.Time;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Threading
{
    /// <summary>
    /// FutexWait and FutexWake (#41, plan §2 "Application API layers"): address-based wait and wake on a 32-bit user word,
    /// what pthreads, CoreCLR and the native runtime's locks build on. A futex is keyed by its address space and address: no
    /// memory is shared between processes (P4), so there are no shared futexes. The word is read and the waiter queued under
    /// one lock, so a wake between them cannot be lost. One lock and one list for every futex for now: buckets wait for a
    /// measurement that asks for them.
    /// </summary>
    internal static unsafe class Futex
    {
        // A timeout is capped there, well beyond any clock reading, so the deadline cannot overflow.
        private const ulong MaxTimeout = 1UL << 62;

        private static SpinLock s_lock;
        private static KernelThread s_waiters;          // in the order in which they came, which is the order in which they are woken (#232)
        private static KernelThread s_last;

        /// <summary>
        /// FutexWait(address, expected, timeout): <see cref="Status.WouldBlock"/> at once unless the 4-byte-aligned word at
        /// <paramref name="address"/> holds <paramref name="expected"/>; otherwise waits for a <see cref="Wake"/>, or
        /// <paramref name="timeout"/> nanoseconds (0: for ever), after which it is <see cref="Status.TimedOut"/>.
        /// </summary>
        public static Status Wait(KernelThread self, ulong address, ulong expected, ulong timeout)
        {
            if ((address & 3) != 0 || (expected >> 32) != 0)
                return Status.InvalidArgument;

            uint word;
            var space = self.Space;
            var state = SpinLock.Acquire(ref s_lock);
            var status = space.CopyIn(address, (byte*)&word, sizeof(uint));
            if (status == Status.Ok && word != (uint)expected)
                status = Status.WouldBlock;
            if (status == Status.Ok && HalCpu.LoadAcquire(ref self.ExitRequested) != 0)
                status = Status.PeerDied;               // its process is being killed (#40): no wait starts
            if (status == Status.Ok)
            {
                self.FutexSpace = space;
                self.FutexAddress = address;
                self.FutexQueued = true;
                self.FutexNext = null;
                if (s_last == null)
                    s_waiters = self;
                else
                    s_last.FutexNext = self;
                s_last = self;
            }

            SpinLock.Release(ref s_lock, state);
            if (status != Status.Ok)
                return status;

            var deadline = timeout == 0 ? 0 : (long)Clock.Nanoseconds + (long)(timeout < MaxTimeout ? timeout : MaxTimeout);
            while (true)
            {
                state = SpinLock.Acquire(ref s_lock);
                var queued = self.FutexQueued;
                var expired = deadline != 0 && (long)Clock.Nanoseconds >= deadline;
                var leave = queued && (expired || HalCpu.LoadAcquire(ref self.ExitRequested) != 0);
                if (leave)
                    Remove(self);
                SpinLock.Release(ref s_lock, state);
                if (!queued)
                    return Status.Ok;
                if (leave)
                    return expired ? Status.TimedOut : Status.PeerDied;
                if (deadline == 0)
                    Scheduler.Block();
                else
                    Scheduler.BlockUntil(deadline);
            }
        }

        /// <summary>FutexWake(address, count): wakes at most <paramref name="count"/> threads waiting on that word in the caller's address space; returns how many.</summary>
        public static Status Wake(KernelThread self, ulong address, ulong count, out ulong woken)
        {
            woken = 0;
            if ((address & 3) != 0)
                return Status.InvalidArgument;
            if (address >= HalMmu.UserLimit)
                return Status.InvalidAddress;

            // Each chosen waiter is woken under the lock (#119). Once it is off the list a waiter that happens to be running
            // (its timeout passed, or a suspension woke it) sees that it was woken and may wait again at once, which re-links
            // it; so nothing may walk its links after the lock is dropped. The wakes only place the threads: a switch waits
            // for the lock to go.
            var space = self.Space;
            var state = SpinLock.Acquire(ref s_lock);
            KernelThread before = null;
            var thread = s_waiters;
            while (thread != null && woken < count)
            {
                var next = thread.FutexNext;
                if (thread.FutexSpace == space && thread.FutexAddress == address)
                {
                    if (before == null)
                        s_waiters = next;
                    else
                        before.FutexNext = next;
                    if (next == null)
                        s_last = before;
                    thread.FutexNext = null;
                    thread.FutexQueued = false;
                    Scheduler.WakeWithoutSwitch(thread);
                    woken++;
                }
                else
                {
                    before = thread;
                }

                thread = next;
            }

            SpinLock.Release(ref s_lock, state);
            Scheduler.PreemptIfRequested();
            return Status.Ok;
        }

        // Under the lock: off the list.
        private static void Remove(KernelThread thread)
        {
            KernelThread before = null;
            for (var t = s_waiters; t != null; before = t, t = t.FutexNext)
            {
                if (t != thread)
                    continue;
                if (before == null)
                    s_waiters = t.FutexNext;
                else
                    before.FutexNext = t.FutexNext;
                if (s_last == t)
                    s_last = before;
                break;
            }

            thread.FutexNext = null;
            thread.FutexQueued = false;
            thread.FutexSpace = null;
        }
    }
}
