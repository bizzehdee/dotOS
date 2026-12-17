using System.Threading;
using DotKernel.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Mm;
using DotKernel.Core.Sync;
using DotKernel.Core.Threading;

namespace DotKernel.Core.Ipc
{
    /// <summary>
    /// Synchronous IPC (#35, plan §7): Send, Call, Recv, Reply and ReplyRecv on endpoints. A message meets its receiver under
    /// the endpoint's lock: its register words, badge and info are handed over in the threads' <see cref="IpcMessage"/>s,
    /// its buffer words copied from the sender's IPC buffer to the receiver's through each one's own page tables (the
    /// checked copies, #28), and its capabilities derived into the receiver's table as children of the sender's, so the
    /// sender can revoke them. A Call leaves the caller waiting for the receiver's one-shot Reply, and lends the caller's
    /// scheduling entity to the receiver until then (#39, <c>Scheduler.Lending.cs</c>), so the call runs in the caller's time.
    /// Threads block through the scheduler, never holding a lock.
    /// </summary>
    internal static unsafe class IpcCalls
    {
        private const Rights EndpointRights = Rights.Send | Rights.Receive | Rights.Duplicate | Rights.Transfer | Rights.Revoke;

        // Guards a reply's hand-over to its caller.
        private static SpinLock s_replyLock;

        /// <summary>EndpointCreate: a new endpoint, its first capability in the caller's table.</summary>
        [KernelAllocates]
        public static Status EndpointCreate(KernelThread self, out ulong handle)
        {
            var quota = self.Process.Quota;
            if (quota != null && !quota.TryCharge(Charges.SmallObject, 0))
            {
                handle = 0;
                return Status.QuotaExceeded;
            }

            var endpoint = new Endpoint();
            if (quota != null)
                endpoint.AttachCharge(quota, Charges.SmallObject, 0);
            var status = CapabilityTree.Grant(self.Process.Capabilities, endpoint, EndpointRights, 0, out handle);
            endpoint.Release();     // the creator's: the capability holds it now, or nothing does
            return status;
        }

        /// <summary>IpcBufferSet(address): 0 for none; otherwise 8-byte aligned and wholly in mapped, writable user memory now.</summary>
        public static Status BufferSet(KernelThread self, ulong address)
        {
            if (address == 0)
            {
                self.IpcBuffer = 0;
                return Status.Ok;
            }

            if ((address & 7) != 0)
                return Status.InvalidAddress;

            // Readable and writable at both ends (it spans at most two pages): read a word and write it back.
            ulong word;
            var space = self.Space;
            var last = address + IpcBuffer.Bytes - 8;
            if (space.CopyIn(address, (byte*)&word, 8) != Status.Ok || space.CopyOut((byte*)&word, address, 8) != Status.Ok
                || space.CopyIn(last, (byte*)&word, 8) != Status.Ok || space.CopyOut((byte*)&word, last, 8) != Status.Ok)
                return Status.InvalidAddress;
            self.IpcBuffer = address;
            return Status.Ok;
        }

        /// <summary>Send and Call. A Call returns the reply in <paramref name="reply"/>.</summary>
        [KernelAllocates]
        public static Status Send(KernelThread self, ulong handle, in IpcMessage message, bool call, out IpcMessage reply)
        {
            reply = default;
            var status = self.Process.Capabilities.Lookup(handle, ObjectType.Endpoint, Rights.Send, out var target, out _, out var badge);
            if (status != Status.Ok)
                return status;
            var endpoint = (Endpoint)target;
            status = Prepare(self, message.Info);
            if (status != Status.Ok)
            {
                endpoint.Release();
                return status;
            }

            var outgoing = message;
            outgoing.Badge = badge;
            self.IpcStatus = Status.Ok;
            KernelThread receiver;
            var state = SpinLock.Acquire(ref endpoint.Lock);
            receiver = Endpoint.Dequeue(ref endpoint.ReceiversHead, ref endpoint.ReceiversTail);
            if (receiver != null)
            {
                Deliver(self, receiver, outgoing);
                endpoint.Messages++;
                endpoint.Release();                 // the receiver's queued reference
                receiver.IpcStatus = Status.Ok;
                if (call)
                {
                    // The receiver leaves its wait only with the caller's entity: see Lend.
                    receiver.ReplyTo = self;
                    self.IpcWaiting = (int)IpcWait.AwaitingReply;
                }
                else
                {
                    Volatile.Write(ref receiver.IpcWaiting, (int)IpcWait.None);
                }
            }
            else if (MessageInfo.IsNonBlocking(message.Info))
            {
                self.IpcStatus = Status.WouldBlock;
            }
            else
            {
                self.Outgoing = outgoing;
                self.IpcIsCall = call;
                self.IpcEndpoint = endpoint;
                self.IpcWaiting = (int)IpcWait.Sending;
                endpoint.AddReference();
                Endpoint.Enqueue(ref endpoint.SendersHead, ref endpoint.SendersTail, self);
            }

            SpinLock.Release(ref endpoint.Lock, state);
            if (receiver != null && call)
                Lend(self, receiver);
            else if (receiver != null)
                Scheduler.Wake(receiver);
            WaitWhileBlocked(self);
            endpoint.Release();
            reply = self.Incoming;
            return self.IpcStatus;
        }

        /// <summary>
        /// Recv: the next message on the endpoint, waiting for one if none is queued, unless <paramref name="nonBlocking"/>,
        /// which returns <see cref="Status.WouldBlock"/> instead.
        /// </summary>
        [KernelAllocates]
        public static Status Receive(KernelThread self, ulong handle, bool nonBlocking, out IpcMessage message)
        {
            message = default;
            var status = self.Process.Capabilities.Lookup(handle, ObjectType.Endpoint, Rights.Receive, out var target, out _, out _);
            if (status != Status.Ok)
            {
                ReturnHeldLoan(self, block: false);
                return status;
            }

            var endpoint = (Endpoint)target;
            self.IpcStatus = Status.Ok;
            var state = SpinLock.Acquire(ref endpoint.Lock);
            var sender = Endpoint.Dequeue(ref endpoint.SendersHead, ref endpoint.SendersTail);
            var wake = false;
            var queued = false;
            KernelThread caller = null;
            if (sender != null)
            {
                Deliver(sender, self, sender.Outgoing);
                endpoint.Messages++;
                endpoint.Release();                 // the sender's queued reference
                sender.IpcStatus = Status.Ok;
                if (sender.IpcIsCall)
                {
                    self.ReplyTo = sender;
                    Volatile.Write(ref sender.IpcWaiting, (int)IpcWait.AwaitingReply);
                    caller = sender;
                }
                else
                {
                    Volatile.Write(ref sender.IpcWaiting, (int)IpcWait.None);
                    wake = true;
                }
            }
            else if (nonBlocking)
            {
                self.IpcStatus = Status.WouldBlock;
            }
            else
            {
                self.IpcEndpoint = endpoint;
                self.IpcWaiting = (int)IpcWait.Receiving;
                endpoint.AddReference();
                Endpoint.Enqueue(ref endpoint.ReceiversHead, ref endpoint.ReceiversTail, self);
                queued = true;
            }

            SpinLock.Release(ref endpoint.Lock, state);

            // A loan still held goes back first (#39): to its replied caller, straight to it when this thread now waits, or to a
            // caller left waiting, whose reply this receive drops.
            ReturnHeldLoan(self, block: queued);
            if (wake)
                Scheduler.Wake(sender);
            if (caller != null)
            {
                self.IpcWaiting = (int)IpcWait.AwaitingLoan;
                if (Scheduler.TakeLoan(self, caller))
                    self.IpcWaiting = (int)IpcWait.None;
            }

            WaitWhileBlocked(self);
            endpoint.Release();
            message = self.Incoming;
            return self.IpcStatus;
        }

        /// <summary>
        /// Reply: the message to the thread whose Call this thread received last; <see cref="Status.InvalidArgument"/> with none.
        /// The caller's entity goes back with it (#39), unless <paramref name="thenReceive"/> (ReplyRecv), whose receive returns it.
        /// </summary>
        [KernelAllocates]
        public static Status Reply(KernelThread self, in IpcMessage message, bool thenReceive = false)
        {
            var caller = self.ReplyTo;
            if (caller == null)
                return Status.InvalidArgument;
            var status = Prepare(self, message.Info);
            if (status != Status.Ok)
                return status;

            self.ReplyTo = null;
            var reply = message;
            reply.Badge = 0;
            var state = SpinLock.Acquire(ref s_replyLock);
            var waiting = caller.IpcWaiting == (int)IpcWait.AwaitingReply;
            if (waiting)
            {
                Deliver(self, caller, reply);
                caller.IpcStatus = Status.Ok;
                Volatile.Write(ref caller.IpcWaiting, (int)IpcWait.None);
            }

            SpinLock.Release(ref s_replyLock, state);
            if (waiting && self.Lender == caller)
            {
                if (!thenReceive)
                    Scheduler.ReturnLoan(self, lenderRunnable: true, block: false);
            }
            else if (waiting)
            {
                Scheduler.Wake(caller);     // its entity came back when this thread received again
            }

            return Status.Ok;
        }

        // A Call delivered to `receiver`, which is off the endpoint's queue: the caller's entity goes with it, straight away when
        // the receiver has switched out, or when the caller blocks otherwise (the receiver waits for it, AwaitingLoan).
        private static void Lend(KernelThread self, KernelThread receiver)
        {
            if (Scheduler.TryClaim(receiver))
            {
                Volatile.Write(ref receiver.IpcWaiting, (int)IpcWait.None);
                Scheduler.HandOver(receiver);
            }
            else
            {
                Volatile.Write(ref receiver.IpcWaiting, (int)IpcWait.AwaitingLoan);
                self.LendTo = receiver;
            }
        }

        // Gives back an entity this thread borrowed: its lender runs on it if its reply was delivered (ReplyRecv).
        private static void ReturnHeldLoan(KernelThread self, bool block)
        {
            var lender = self.Lender;
            if (lender != null)
                Scheduler.ReturnLoan(self, HalCpu.LoadAcquire(ref lender.IpcWaiting) == (int)IpcWait.None, block);
        }

        // A message's form before it is queued or delivered: counts in range, a buffer when it needs one, and every capability
        // it names one the sender may transfer. (A capability closed after this arrives as 0.)
        private static Status Prepare(KernelThread self, ulong info)
        {
            if (!MessageInfo.IsValid(info))
                return Status.InvalidArgument;
            var capabilities = MessageInfo.Capabilities(info);
            if ((MessageInfo.Words(info) > MessageInfo.RegisterWords || capabilities != 0) && self.IpcBuffer == 0)
                return Status.InvalidArgument;
            if (capabilities == 0)
                return Status.Ok;

            var handles = stackalloc ulong[IpcBuffer.MaxCapabilities];
            if (self.Space.CopyIn(self.IpcBuffer + IpcBuffer.CapabilitiesOffset, (byte*)handles, (ulong)capabilities * 8) != Status.Ok)
                return Status.InvalidAddress;
            for (var i = 0; i < capabilities; i++)
            {
                var status = self.Process.Capabilities.Lookup(handles[i], ObjectType.None, Rights.Transfer, out var target, out _, out _);
                if (status != Status.Ok)
                    return status;

                // A memory object leaves the sender's address space now, on every CPU, with no lock held (#37).
                if (target is MemoryObject memory)
                    memory.Unmap();
                target.Release();
            }

            return Status.Ok;
        }

        // Hands the message to `to`: buffer words, capabilities (a missing or untransferable one arrives as 0), registers.
        [KernelAllocates]
        private static void Deliver(KernelThread from, KernelThread to, in IpcMessage message)
        {
            var words = MessageInfo.Words(message.Info);
            var capabilities = MessageInfo.Capabilities(message.Info);
            if (to.IpcBuffer == 0)
            {
                words = words < MessageInfo.RegisterWords ? words : MessageInfo.RegisterWords;
                capabilities = 0;
            }

            var extra = words - MessageInfo.RegisterWords;
            if (extra > 0)
            {
                var copied = stackalloc ulong[IpcBuffer.BufferWords];
                var bytes = (ulong)extra * 8;
                if (from.Space.CopyIn(from.IpcBuffer, (byte*)copied, bytes) != Status.Ok
                    || to.Space.CopyOut((byte*)copied, to.IpcBuffer, bytes) != Status.Ok)
                    words = MessageInfo.RegisterWords;
            }

            if (capabilities > 0)
            {
                var handles = stackalloc ulong[IpcBuffer.MaxCapabilities];
                if (from.Space.CopyIn(from.IpcBuffer + IpcBuffer.CapabilitiesOffset, (byte*)handles, (ulong)capabilities * 8) != Status.Ok)
                    capabilities = 0;
                for (var i = 0; i < capabilities; i++)
                    handles[i] = Transfer(from, to, handles[i]);

                if (to.Space.CopyOut((byte*)handles, to.IpcBuffer + IpcBuffer.CapabilitiesOffset, (ulong)capabilities * 8) != Status.Ok)
                    capabilities = 0;
            }

            to.Incoming = message;
            to.Incoming.Info = MessageInfo.Make(MessageInfo.Label(message.Info), words, capabilities);
        }

        // One capability into the receiver's table, or 0: derived as a child of the sender's, or moved when its object is
        // move-only (a memory object, #37), whose frames then pass to the receiver's process. A memory object mapped again
        // since the message was prepared stays with the sender: it cannot be unmapped under the endpoint's lock.
        [KernelAllocates]
        private static ulong Transfer(KernelThread from, KernelThread to, ulong handle)
        {
            var table = from.Process.Capabilities;
            if (table.Lookup(handle, ObjectType.MemoryObject, Rights.Transfer, out var target, out _, out _) == Status.Ok)
            {
                // The receiver pays for it from now on, or it stays (#38).
                var memory = (MemoryObject)target;
                ulong moved = 0;
                var payer = to.Process.Quota;
                if (memory.TryBeginMove(payer))
                {
                    var done = CapabilityTree.Move(table, handle, Rights.Transfer, to.Process.Capabilities, out moved) == Status.Ok;
                    memory.EndMove(done, to.Process.Id, payer);
                }

                target.Release();
                return moved;
            }

            return CapabilityTree.Derive(table, handle, Rights.Transfer, Rights.All, 0, to.Process.Capabilities, out var derived) == Status.Ok ? derived : 0;
        }

        // Waits until the IPC state says done, or, for a receiver waiting for its caller's entity, until the entity has been
        // published; then runs on that entity (#39). So a server's code never runs a Call in its own time.
        private static void WaitWhileBlocked(KernelThread self)
        {
            while (true)
            {
                var waiting = HalCpu.LoadAcquire(ref self.IpcWaiting);
                if (waiting == (int)IpcWait.None)
                    break;
                if (waiting == (int)IpcWait.AwaitingLoan && HalCpu.LoadAcquire(ref self.LoanReady) != 0)
                {
                    self.IpcWaiting = (int)IpcWait.None;
                    break;
                }

                Scheduler.Block();
            }

            if (HalCpu.LoadAcquire(ref self.LoanReady) != 0)
                Scheduler.AdoptLoan(self);
        }
    }
}
