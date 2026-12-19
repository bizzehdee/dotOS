using System.Threading;
using DotKernel.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Sync;
using DotKernel.Core.Threading;

namespace DotKernel.Core.Ipc
{
    /// <summary>
    /// A rendezvous point for synchronous IPC (#35): threads blocked to send and threads blocked to receive, each queue
    /// first in, first out, under the endpoint's lock. Senders block until a receiver arrives, so a queue holds at most one
    /// entry per blocked thread, which the thread quota bounds (#38). Each queued thread holds a reference. Once no
    /// capability with the Receive right is left (#40), nothing can ever receive from it: it closes, every queued thread
    /// completes with <see cref="Status.PeerDied"/>, and so does every later Send, Call and Recv.
    /// </summary>
    internal sealed class Endpoint : KernelObject
    {
        internal SpinLock Lock;

        [KernelAllocates]
        public Endpoint()
        {
        }

        public override ObjectType Type => ObjectType.Endpoint;

        internal KernelThread SendersHead;
        internal KernelThread SendersTail;
        internal KernelThread ReceiversHead;
        internal KernelThread ReceiversTail;

        /// <summary>Messages delivered through it, for the ping-pong benchmark (#35).</summary>
        public long Messages;

        // Capabilities to it that carry the Receive right (#40). It only falls: a new one is derived from one still counted.
        private int _receiveCapabilities;

        /// <summary>Set under the lock once its last Receive capability has gone (#40); never cleared.</summary>
        internal bool Closed;

        protected override void Unreferenced() => Kernel.Free(this);

        public override void CapabilityAdded(Rights rights)
        {
            if ((rights & Rights.Receive) != 0)
                Interlocked.Add(ref _receiveCapabilities, 1);
        }

        public override void CapabilityRemoved(Capability capability)
        {
            if ((capability.Rights & Rights.Receive) != 0 && Interlocked.Add(ref _receiveCapabilities, -1) == 0)
                Close();
        }

        /// <summary>For a test scenario: whether a sender is queued.</summary>
        public bool HasSenders
        {
            get
            {
                var state = SpinLock.Acquire(ref Lock);
                var queued = SendersHead != null;
                SpinLock.Release(ref Lock, state);
                return queued;
            }
        }

        // Nothing can receive from it any more: it closes, and the queued threads complete with PeerDied. No lock held.
        private void Close()
        {
            var state = SpinLock.Acquire(ref Lock);
            Closed = true;
            var senders = SendersHead;
            var receivers = ReceiversHead;
            SendersHead = SendersTail = null;
            ReceiversHead = ReceiversTail = null;
            SpinLock.Release(ref Lock, state);
            Complete(senders);
            Complete(receivers);
        }

        // Each thread of a queue taken off the endpoint: PeerDied, and the reference it held while queued.
        private void Complete(KernelThread thread)
        {
            while (thread != null)
            {
                var next = thread.IpcNext;
                thread.IpcNext = null;
                thread.IpcStatus = Status.PeerDied;
                Volatile.Write(ref thread.IpcWaiting, (int)IpcWait.None);
                Scheduler.Wake(thread);
                Release();
                thread = next;
            }
        }

        /// <summary>
        /// For a queued thread whose process is being killed (#40), from that thread: takes it off whichever queue holds it,
        /// ending its wait with <see cref="Status.PeerDied"/>; false when it is on neither, because a partner has taken it.
        /// </summary>
        internal bool TryCancel(KernelThread thread)
        {
            var state = SpinLock.Acquire(ref Lock);
            var removed = Remove(ref SendersHead, ref SendersTail, thread) || Remove(ref ReceiversHead, ref ReceiversTail, thread);
            if (removed)
            {
                thread.IpcStatus = Status.PeerDied;
                thread.IpcWaiting = (int)IpcWait.None;
            }

            SpinLock.Release(ref Lock, state);
            if (removed)
                Release();          // the reference it held while queued
            return removed;
        }

        internal static bool Remove(ref KernelThread head, ref KernelThread tail, KernelThread thread)
        {
            KernelThread before = null;
            for (var t = head; t != null; before = t, t = t.IpcNext)
            {
                if (t != thread)
                    continue;
                if (before == null)
                    head = t.IpcNext;
                else
                    before.IpcNext = t.IpcNext;
                if (tail == t)
                    tail = before;
                t.IpcNext = null;
                return true;
            }

            return false;
        }

        internal static void Enqueue(ref KernelThread head, ref KernelThread tail, KernelThread thread)
        {
            thread.IpcNext = null;
            if (tail == null)
                head = thread;
            else
                tail.IpcNext = thread;
            tail = thread;
        }

        internal static KernelThread Dequeue(ref KernelThread head, ref KernelThread tail)
        {
            var thread = head;
            if (thread == null)
                return null;
            head = thread.IpcNext;
            if (head == null)
                tail = null;
            thread.IpcNext = null;
            return thread;
        }
    }
}
