using System.Threading;
using DotKernel.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Sync;
using DotKernel.Core.Threading;

namespace DotKernel.Core.Ipc
{
    /// <summary>
    /// An asynchronous signal (#36): a 64-bit word that signals OR into, and threads wait on. A signal with a waiter queued
    /// hands the whole word to the first waiter and wakes it; otherwise the bits accumulate until the next wait, which takes
    /// and clears them. Safe to signal from interrupt context (an IRQ, <see cref="IrqHandler"/>).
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

        protected override void Unreferenced() => Kernel.Free(this);

        public void Signal(ulong bits)
        {
            var state = SpinLock.Acquire(ref Lock);
            var waiter = Endpoint.Dequeue(ref _waitersHead, ref _waitersTail);
            if (waiter != null)
            {
                waiter.Incoming.Badge = _word | bits;
                _word = 0;
                Release();                              // the waiter's queued reference; the signaller holds another
                Volatile.Write(ref waiter.IpcWaiting, (int)IpcWait.None);
            }
            else
            {
                _word |= bits;
            }

            SpinLock.Release(ref Lock, state);
            if (waiter != null)
                Scheduler.Wake(waiter);
        }

        /// <summary>
        /// The word, cleared. While it is 0, waits for a signal when <paramref name="block"/>, and otherwise returns false; also
        /// false, waiting no longer, once the thread's process is being killed (#40).
        /// </summary>
        public bool TryWait(KernelThread self, bool block, out ulong word)
        {
            var state = SpinLock.Acquire(ref Lock);
            word = _word;
            if (word != 0 || !block)
            {
                _word = 0;
                SpinLock.Release(ref Lock, state);
                return word != 0;
            }

            if (HalCpu.LoadAcquire(ref self.ExitRequested) != 0)
            {
                // Its process is being killed (#40): no wait starts.
                SpinLock.Release(ref Lock, state);
                return false;
            }

            self.IpcWaiting = (int)IpcWait.Receiving;
            AddReference();
            Endpoint.Enqueue(ref _waitersHead, ref _waitersTail, self);
            SpinLock.Release(ref Lock, state);
            while (HalCpu.LoadAcquire(ref self.IpcWaiting) != (int)IpcWait.None)
            {
                if (HalCpu.LoadAcquire(ref self.ExitRequested) != 0 && TryCancel(self))
                    return false;
                Scheduler.Block();
            }

            word = self.Incoming.Badge;
            return true;
        }

        // A waiter whose process is being killed (#40), woken by the reaper: off the queue, unless a signal took it first.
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
