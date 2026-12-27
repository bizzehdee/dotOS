using System.Threading;
using DotKernel.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Mm;
using DotKernel.Core.Sync;
using DotKernel.Core.Threading;
using DotKernel.Hal.Contracts;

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
    /// <remarks>
    /// Death (#40): a call ends with <see cref="Status.PeerDied"/> when the thread holding its reply exits, or drops it by
    /// receiving another call, or when no capability with the Receive right to its endpoint is left (<see cref="Endpoint"/>).
    /// A thread whose process is being killed does not start a wait, and takes itself off an endpoint's queue when woken; a
    /// killed caller's entity is recalled from its server (<c>Scheduler.Abandon</c>).
    /// </remarks>
    internal static unsafe class IpcCalls
    {
        private const Rights EndpointRights = Rights.Send | Rights.Receive | Rights.Duplicate | Rights.Transfer | Rights.Revoke;

        /// <summary>
        /// Guards the reply pairs (<see cref="KernelThread.ReplyTo"/>, <see cref="KernelThread.ReplyFrom"/>) and a reply's hand-over
        /// to its caller. Taken after an endpoint's lock or a CPU's, never before.
        /// </summary>
        internal static SpinLock ReplyLock;

        /// <summary>
        /// EndpointShut(endpoint, reason) (#57, needs <see cref="Rights.Receive"/>): closes the endpoint now, so its queued
        /// threads and every later Send, Call and Recv complete with <paramref name="reason"/>, which must be
        /// <see cref="Status.DeviceRemoved"/> or <see cref="Status.PeerDied"/>. Only its server can say why it closed.
        /// </summary>
        public static Status EndpointShut(KernelThread self, ulong handle, ulong reason)
        {
            if (reason != (ulong)Status.DeviceRemoved && reason != (ulong)Status.PeerDied)
                return Status.InvalidArgument;
            var status = self.Process.Capabilities.Lookup(handle, ObjectType.Endpoint, Rights.Receive, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            var endpoint = (Endpoint)target;
            endpoint.Shut((Status)reason);
            endpoint.Release();
            return Status.Ok;
        }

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
            if (status == Status.Ok)
            {
                var outgoing = message;
                outgoing.Badge = badge;
                status = SendTo(self, endpoint, outgoing, call, out reply);
            }

            endpoint.Release();
            return status;
        }

        /// <summary>
        /// For a fault in user mode (#41, <see cref="ExceptionPorts"/>): the faulting thread calls <paramref name="endpoint"/>
        /// with <paramref name="message"/>, whose buffer words are its <see cref="KernelThread.ExceptionState"/>, not its IPC
        /// buffer's. The caller holds a reference on the endpoint.
        /// </summary>
        [KernelAllocates]
        internal static Status CallFromKernel(KernelThread self, Endpoint endpoint, in IpcMessage message, out IpcMessage reply)
        {
            self.IpcKernelWords = true;
            var status = SendTo(self, endpoint, message, call: true, out reply);
            self.IpcKernelWords = false;
            return status;
        }

        // Send and Call on an endpoint the caller holds a reference on, with the message prepared and badged.
        [KernelAllocates]
        private static Status SendTo(KernelThread self, Endpoint endpoint, in IpcMessage outgoing, bool call, out IpcMessage reply)
        {
            self.IpcStatus = Status.Ok;
            KernelThread receiver = null;
            KernelThread dropped = null;
            var state = SpinLock.Acquire(ref endpoint.Lock);
            if (endpoint.Closed || ExitRequested(self))
                self.IpcStatus = endpoint.Closed ? endpoint.CloseReason : Status.PeerDied;     // nothing can receive (#40, #57), or this thread's process is being killed
            else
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
                    dropped = Pair(receiver, self);
                    self.IpcWaiting = (int)IpcWait.AwaitingReply;
                }
                else
                {
                    receiver.AddReference();
                    Volatile.Write(ref receiver.IpcWaiting, (int)IpcWait.None);
                }
            }
            else if (self.IpcStatus == Status.Ok && MessageInfo.IsNonBlocking(outgoing.Info))
            {
                self.IpcStatus = Status.WouldBlock;
            }
            else if (self.IpcStatus == Status.Ok)
            {
                self.Outgoing = outgoing;
                self.IpcIsCall = call;
                self.IpcEndpoint = endpoint;
                self.IpcWaiting = (int)IpcWait.Sending;
                endpoint.AddReference();
                Endpoint.Enqueue(ref endpoint.SendersHead, ref endpoint.SendersTail, self);
            }

            SpinLock.Release(ref endpoint.Lock, state);
            if (dropped != null)
                Scheduler.WakeAndRelease(dropped);
            if (receiver != null && call)
                Lend(self, receiver);
            else if (receiver != null)
                Scheduler.WakeAndRelease(receiver);
            WaitWhileBlocked(self, endpoint);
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
            KernelThread sender = null;
            KernelThread dropped = null;
            if (endpoint.Closed || ExitRequested(self))
                self.IpcStatus = endpoint.Closed ? endpoint.CloseReason : Status.PeerDied;     // it is closed (#40, #57), or this thread's process is being killed
            else
                sender = Endpoint.Dequeue(ref endpoint.SendersHead, ref endpoint.SendersTail);
            var wake = false;
            var queued = false;
            KernelThread caller = null;
            if (sender != null)
            {
                Deliver(sender, self, sender.Outgoing);
                endpoint.Messages++;
                endpoint.Release();                 // the sender's queued reference
                sender.IpcStatus = Status.Ok;
                sender.AddReference();              // off the queue, a killed one can run, exit and be freed (#145)
                if (sender.IpcIsCall)
                {
                    dropped = Pair(self, sender);
                    Volatile.Write(ref sender.IpcWaiting, (int)IpcWait.AwaitingReply);
                    caller = sender;
                }
                else
                {
                    Volatile.Write(ref sender.IpcWaiting, (int)IpcWait.None);
                    wake = true;
                }
            }
            else if (self.IpcStatus == Status.Ok && nonBlocking)
            {
                self.IpcStatus = Status.WouldBlock;
            }
            else if (self.IpcStatus == Status.Ok)
            {
                self.IpcEndpoint = endpoint;
                self.IpcWaiting = (int)IpcWait.Receiving;
                endpoint.AddReference();
                Endpoint.Enqueue(ref endpoint.ReceiversHead, ref endpoint.ReceiversTail, self);
                queued = true;
            }

            SpinLock.Release(ref endpoint.Lock, state);

            // A loan still held goes back first (#39): to its replied caller, straight to it when this thread now waits, or to a
            // caller left waiting, or to one whose reply this receive dropped (#40), which then runs.
            ReturnHeldLoan(self, block: queued);
            if (dropped != null)
                Scheduler.WakeAndRelease(dropped);
            if (wake)
                Scheduler.WakeAndRelease(sender);
            if (caller != null)
            {
                self.IpcWaiting = (int)IpcWait.AwaitingLoan;
                if (Scheduler.TakeLoan(self, caller) != Scheduler.Loan.Deferred)
                    self.IpcWaiting = (int)IpcWait.None;
                Scheduler.ReleaseAnywhere(caller);
            }

            WaitWhileBlocked(self, endpoint);
            endpoint.Release();
            message = self.Incoming;
            return self.IpcStatus;
        }

        /// <summary>
        /// Reply: the message to the thread whose Call this thread received last; <see cref="Status.InvalidArgument"/> with none,
        /// unless <paramref name="thenReceive"/> (ReplyRecv), which then only receives. The caller's entity goes back with it (#39),
        /// unless <paramref name="thenReceive"/>, whose receive returns it. A reply whose caller was killed meanwhile (#40) is
        /// dropped, and the call still succeeds.
        /// </summary>
        [KernelAllocates]
        public static Status Reply(KernelThread self, in IpcMessage message, bool thenReceive = false) =>
            Reply(self, message, thenReceive, exception: false, null);

        /// <summary>
        /// ExceptionReply(action, state) (#41): answers the exception call this thread holds with <paramref name="action"/>
        /// (<see cref="ExceptionMessage.Resume"/> or <see cref="ExceptionMessage.Kill"/>) and, unless
        /// <paramref name="stateAddress"/> is 0, the <see cref="ThreadRegisters"/> to resume with, which must be valid.
        /// <see cref="Status.InvalidArgument"/> when it holds no exception call.
        /// </summary>
        [KernelAllocates]
        public static Status ExceptionReply(KernelThread self, ulong action, ulong stateAddress)
        {
            if (action != ExceptionMessage.Resume && action != ExceptionMessage.Kill)
                return Status.InvalidArgument;
            ThreadRegisters registers;
            ThreadRegisters* given = null;
            if (stateAddress != 0)
            {
                var status = self.Space.CopyIn(stateAddress, (byte*)&registers, ThreadRegisters.Size);
                if (status != Status.Ok)
                    return status;
                if (!UserRegisters.IsValid(&registers, HalMmu.UserLimit))
                    return Status.InvalidArgument;
                given = &registers;
            }

            IpcMessage message = default;
            message.Info = MessageInfo.Make(action, 0, 0);
            return Reply(self, message, thenReceive: false, exception: true, given);
        }

        [KernelAllocates]
        private static Status Reply(KernelThread self, in IpcMessage message, bool thenReceive, bool exception, ThreadRegisters* exceptionState)
        {
            // An exception reply needs an exception call to answer (one dropped by a kill is answered, and dropped).
            var state = SpinLock.Acquire(ref ReplyLock);
            var held = self.ReplyAbandoned || (self.ReplyTo != null && (!exception || self.ReplyTo.InException));
            SpinLock.Release(ref ReplyLock, state);
            if (!held)
                return thenReceive ? Status.Ok : Status.InvalidArgument;
            var status = Prepare(self, message.Info);
            if (status != Status.Ok)
                return status;

            var reply = message;
            reply.Badge = 0;
            state = SpinLock.Acquire(ref ReplyLock);
            var caller = self.ReplyTo;
            self.ReplyTo = null;
            self.ReplyAbandoned = false;
            var waiting = caller != null && caller.IpcWaiting == (int)IpcWait.AwaitingReply;
            var wake = false;
            if (caller != null)
                caller.ReplyFrom = null;
            if (waiting)
            {
                Deliver(self, caller, reply);
                if (exceptionState != null && caller.InException)
                {
                    caller.ExceptionState = *exceptionState;
                    caller.ExceptionStateSet = true;
                }

                caller.IpcStatus = Status.Ok;
                wake = self.Lender != caller;
                if (wake)
                    caller.AddReference();
                Volatile.Write(ref caller.IpcWaiting, (int)IpcWait.None);
            }

            SpinLock.Release(ref ReplyLock, state);
            if (waiting && !wake)
            {
                Scheduler.PauseAfterReply();
                if (!thenReceive)
                    Scheduler.ReturnLoan(self, lenderRunnable: true, block: false);
            }
            else if (wake)
            {
                Scheduler.WakeAndRelease(caller);     // its entity came back when this thread received again, or was recalled
            }

            return Status.Ok;
        }

        // Under the endpoint's lock: `server` will answer `caller`. A reply `server` still held is dropped: its caller completes
        // with PeerDied (#40) and is returned with a reference, for the caller of this to wake once no lock is held.
        private static KernelThread Pair(KernelThread server, KernelThread caller)
        {
            var state = SpinLock.Acquire(ref ReplyLock);
            var previous = server.ReplyTo;
            KernelThread dropped = null;
            if (previous != null)
            {
                previous.ReplyFrom = null;
                if (previous.IpcWaiting == (int)IpcWait.AwaitingReply)
                {
                    previous.IpcStatus = Status.PeerDied;
                    previous.AddReference();
                    Volatile.Write(ref previous.IpcWaiting, (int)IpcWait.None);
                    dropped = previous;
                }
            }

            server.ReplyTo = caller;
            server.ReplyAbandoned = false;
            caller.ReplyFrom = server;
            SpinLock.Release(ref ReplyLock, state);
            return dropped;
        }

        private static bool ExitRequested(KernelThread thread) => HalCpu.LoadAcquire(ref thread.ExitRequested) != 0;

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
                // 0 is an empty slot (#124): it carries nothing and arrives as 0, as an untransferable capability does.
                if (handles[i] == 0)
                    continue;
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

            // A thread held in an exception call (#41) gets only the reply's register words: nothing lands in its IPC buffer
            // or its table behind its back.
            if (to.IpcBuffer == 0 || to.InException)
            {
                words = words < MessageInfo.RegisterWords ? words : MessageInfo.RegisterWords;
                capabilities = 0;
            }

            var extra = words - MessageInfo.RegisterWords;
            if (extra > 0 && from.IpcKernelWords)
            {
                // An exception message's buffer words are the faulting thread's registers (#41).
                extra = extra < ThreadRegisters.Words ? extra : ThreadRegisters.Words;
                words = MessageInfo.RegisterWords + extra;
                fixed (ThreadRegisters* registers = &from.ExceptionState)
                {
                    if (to.Space.CopyOut((byte*)registers, to.IpcBuffer, (ulong)extra * 8) != Status.Ok)
                        words = MessageInfo.RegisterWords;
                }
            }
            else if (extra > 0)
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
            if (handle == 0)
                return 0;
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
        // published; then runs on that entity (#39). So a server's code never runs a Call in its own time. A thread whose
        // process is being killed takes itself off the endpoint's queue (#40): the reaper wakes it.
        private static void WaitWhileBlocked(KernelThread self, Endpoint endpoint)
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

                if ((waiting == (int)IpcWait.Sending || waiting == (int)IpcWait.Receiving) && ExitRequested(self) && endpoint.TryCancel(self))
                    break;
                Scheduler.Block();
            }

            if (HalCpu.LoadAcquire(ref self.LoanReady) != 0)
                Scheduler.AdoptLoan(self);
        }
    }
}
