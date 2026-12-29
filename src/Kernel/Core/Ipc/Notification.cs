using System.Threading;
using DotKernel.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Sync;
using DotKernel.Core.Threading;
using DotKernel.Core.Time;

namespace DotKernel.Core.Ipc
{
    /// <summary>
    /// An asynchronous signal (#36): a 64-bit word that signals OR into, and threads wait on. A signal with a waiter queued
    /// hands the whole word to the first waiter and wakes it; otherwise the bits accumulate until the next wait, which takes
    /// and clears them. Once no capability with the Wait right is left, <c>NotifySignal</c> says so (#184). Safe to signal from interrupt context (an IRQ, <see cref="IrqHandler"/>).
    /// </summary>
    internal sealed class Notification : KernelObject
    {
        internal SpinLock Lock;
        private ulong _word;
        private KernelThread _waitersHead;
        private KernelThread _waitersTail;

        [KernelAllocates]
        public Notification()
        {
        }

        public override ObjectType Type => ObjectType.Notification;

        // Capabilities to it that carry the Wait right (#184). It only falls: a new one is derived from one still counted.
        private int _waitCapabilities;
        private int _abandoned;

        /// <summary>Whether its last capability with the Wait right has gone (#184), so that nobody can wait for it ever again.</summary>
        public bool IsAbandoned => HalCpu.LoadAcquire(ref _abandoned) != 0;

        protected override void Unreferenced() => Kernel.Free(this);

        public override void CapabilityAdded(Rights rights)
        {
            if ((rights & Rights.Wait) != 0)
                Interlocked.Add(ref _waitCapabilities, 1);
        }

        public override void CapabilityRemoved(Capability capability)
        {
            if ((capability.Rights & Rights.Wait) != 0 && Interlocked.Add(ref _waitCapabilities, -1) == 0)
                Volatile.Write(ref _abandoned, 1);
        }

        public void Signal(ulong bits)
        {
            var state = SpinLock.Acquire(ref Lock);
            var waiter = Endpoint.Dequeue(ref _waitersHead, ref _waitersTail);
            if (waiter != null)
            {
                waiter.Incoming.Badge = _word | bits;
                _word = 0;
                Release();                              // the waiter's queued reference; the signaller holds another
                waiter.AddReference();
                Volatile.Write(ref waiter.IpcWaiting, (int)IpcWait.None);
            }
            else
            {
                _word |= bits;
            }

            SpinLock.Release(ref Lock, state);
            if (waiter != null)
                Scheduler.WakeAndRelease(waiter);
        }

        /// <summary>
        /// The word, cleared. While it is 0, waits for a signal when <paramref name="block"/>, until
        /// <paramref name="deadline"/> on the kernel clock (0: for ever, #53), and otherwise gives
        /// <see cref="Status.WouldBlock"/>. <see cref="Status.TimedOut"/> once the deadline passes; WouldBlock, waiting no
        /// longer, once the thread's process is being killed (#40).
        /// </summary>
        public Status Wait(KernelThread self, bool block, long deadline, out ulong word)
        {
            var state = SpinLock.Acquire(ref Lock);
            word = _word;
            if (word != 0 || !block)
            {
                _word = 0;
                SpinLock.Release(ref Lock, state);
                return word != 0 ? Status.Ok : Status.WouldBlock;
            }

            if (HalCpu.LoadAcquire(ref self.ExitRequested) != 0)
            {
                // Its process is being killed (#40): no wait starts.
                SpinLock.Release(ref Lock, state);
                return Status.WouldBlock;
            }

            self.IpcWaiting = (int)IpcWait.Receiving;
            AddReference();
            Endpoint.Enqueue(ref _waitersHead, ref _waitersTail, self);
            SpinLock.Release(ref Lock, state);
            while (HalCpu.LoadAcquire(ref self.IpcWaiting) != (int)IpcWait.None)
            {
                if (HalCpu.LoadAcquire(ref self.ExitRequested) != 0 && TryCancel(self))
                    return Status.WouldBlock;
                if (deadline != 0 && (long)Clock.Nanoseconds >= deadline && TryCancel(self))
                    return Status.TimedOut;
                if (deadline == 0)
                    Scheduler.Block();
                else
                    Scheduler.BlockUntil(deadline);
            }

            word = self.Incoming.Badge;
            return Status.Ok;
        }

        // A waiter whose process is being killed (#40), woken by the reaper, or whose timeout passed (#53): off the queue,
        // unless a signal took it first.
        private bool TryCancel(KernelThread self)
        {
            var state = SpinLock.Acquire(ref Lock);
            var removed = Endpoint.Remove(ref _waitersHead, ref _waitersTail, self);
            if (removed)
                self.IpcWaiting = (int)IpcWait.None;
            SpinLock.Release(ref Lock, state);
            if (removed)
                Release();          // the reference it held while queued
            return removed;
        }
    }
}
