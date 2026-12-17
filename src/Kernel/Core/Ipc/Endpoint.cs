using DotKernel.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Sync;
using DotKernel.Core.Threading;

namespace DotKernel.Core.Ipc
{
    /// <summary>
    /// A rendezvous point for synchronous IPC (#35): threads blocked to send and threads blocked to receive, each queue
    /// first in, first out, under the endpoint's lock. Senders block until a receiver arrives, so a queue holds at most one
    /// entry per blocked thread, which the thread quota bounds (#38). Each queued thread holds a reference.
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

        protected override void Unreferenced() => Kernel.Free(this);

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
