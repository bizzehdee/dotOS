using DotOS.Abi;
using DotKernel.Core.Rt;
using DotOS.User.Runtime;

namespace DotOS.Ipc
{
    /// <summary>What a generated server dispatcher implements (#46).</summary>
    public interface IIpcDispatcher
    {
        /// <summary>The protocol of the interface it serves.</summary>
        ushort Protocol { get; }

        /// <summary>
        /// Runs method <paramref name="method"/> with the arguments in <paramref name="request"/>, writing its out values to
        /// <paramref name="reply"/>; the method's status, or <see cref="Status.NotImplemented"/> for an unknown method.
        /// </summary>
        Status Dispatch(ushort method, ref IpcReader request, ref IpcWriter reply);
    }

    /// <summary>Generated proxies' one call (#46): a <c>Call</c> on an endpoint, with the message laid out as <see cref="IpcWire"/> says.</summary>
    public static unsafe class IpcClient
    {
        /// <summary>
        /// Calls <paramref name="endpoint"/> with <paramref name="request"/> under <paramref name="label"/>. The kernel's status
        /// is the result (<see cref="Status.PeerDied"/> for a dead server, <see cref="Status.InvalidArgument"/> for an
        /// overflowed request, which is never sent); when it is Ok, <paramref name="reply"/> holds the reply, its label the
        /// method's own status.
        /// </summary>
        public static Status Call(Endpoint endpoint, ulong label, ref IpcWriter request, out IpcReader reply)
        {
            reply = default;
            if (request.Overflowed)
                return Status.InvalidArgument;
            var buffer = IpcBuffers.Current();
            if (buffer == null)
                return Status.QuotaExceeded;

            IpcRegisters registers = default;
            IpcBuffers.Load(ref request, label, buffer, ref registers);
            var status = Syscalls.Ipc(SyscallNumber.Call, endpoint.Handle, ref registers);
            if (status != Status.Ok)
                return status;
            IpcBuffers.Store(ref registers, buffer, ref reply);
            return Status.Ok;
        }
    }

    /// <summary>
    /// Serves an endpoint with a generated dispatcher (#46): receive a call, dispatch it, reply and receive the next in one
    /// <c>ReplyRecv</c>. A call that does not decode is answered <see cref="Status.InvalidArgument"/> and never reaches the
    /// implementation. The implementation owns the capabilities its parameters received; every other capability that came
    /// with the call (another protocol, an unknown method, a request that does not decode, or more than the method reads)
    /// is closed before the reply, so no client can fill the server's table (#123). A reply the kernel refuses (a
    /// capability the server cannot send) is replaced by one carrying only the kernel's status, so no caller is left
    /// waiting (#124). Returns when receiving fails (the endpoint is closed, or the process is ending).
    /// </summary>
    public static unsafe class IpcServer
    {
        [System.ThreadStatic]
        private static ulong t_callerBadge;

        [System.ThreadStatic]
        private static ulong[] t_releases;

        [System.ThreadStatic]
        private static int t_releaseCount;

        /// <summary>The badge of the capability the call being served came through (#35): who is calling.</summary>
        public static ulong CallerBadge => t_callerBadge;

        public static Status Serve(Endpoint endpoint, IIpcDispatcher dispatcher)
        {
            var buffer = IpcBuffers.Current();
            if (buffer == null)
                return Status.QuotaExceeded;

            IpcRegisters registers = default;
            var status = Syscalls.Ipc(SyscallNumber.Recv, endpoint.Handle, ref registers);
            while (true)
            {
                if (status != Status.Ok)
                    return status;

                IpcReader request = default;
                IpcBuffers.Store(ref registers, buffer, ref request);
                t_callerBadge = registers.Badge;
                var reply = new IpcWriter();
                Status result;
                var handedOver = 0;
                if (IpcWire.Protocol(request.Label) != dispatcher.Protocol)
                {
                    result = Status.NotImplemented;
                }
                else
                {
                    result = dispatcher.Dispatch(IpcWire.Method(request.Label), ref request, ref reply);
                    if (!request.Failed)
                        handedOver = request.CapabilitiesRead;
                    if (request.Failed || reply.Overflowed)
                    {
                        result = Status.InvalidArgument;
                        reply.Clear();
                    }
                }

                for (var i = handedOver; i < request.CapabilityCount; i++)
                    Syscalls.CapClose(request.CapabilityAt(i));

                registers = default;
                IpcBuffers.Load(ref reply, (ulong)result, buffer, ref registers);

                // Capabilities to close once the reply has gone (#49) need the reply and the receive apart.
                var releasing = t_releaseCount > 0;
                status = Answer(endpoint, ref registers, thenReceive: !releasing);
                if (releasing)
                {
                    for (var i = 0; i < t_releaseCount; i++)
                        Syscalls.CapClose(t_releases[i]);
                    t_releaseCount = 0;
                    registers = default;
                    status = Syscalls.Ipc(SyscallNumber.Recv, endpoint.Handle, ref registers);
                }

                // Nothing could be sent: receive on its own.
                if (status != Status.Ok)
                {
                    registers = default;
                    status = Syscalls.Ipc(SyscallNumber.Recv, endpoint.Handle, ref registers);
                }

                // Memory that the caller had no room for has stayed here (#254). What moved is another's: its handle means nothing any more.
                for (var i = 0; i < reply.CapabilityCount; i++)
                {
                    if (reply.IsMemory(i))
                        Syscalls.CapClose(reply.Capability(i));
                }
            }
        }

        /// <summary>
        /// Closes <paramref name="handle"/> once the reply to the call being served has gone (#49), for a capability made
        /// only to be sent in that reply: the receiver's copy is a child of it and stays. At most
        /// <see cref="IpcWire.MaxCapabilities"/> per call; false when that many are waiting already.
        /// </summary>
        public static bool ReleaseAfterReply(ulong handle)
        {
            t_releases ??= new ulong[IpcWire.MaxCapabilities];
            if (t_releaseCount >= IpcWire.MaxCapabilities)
                return false;
            t_releases[t_releaseCount++] = handle;
            return true;
        }

        // The reply, then a receive when asked (ReplyRecv). When the kernel refuses the reply itself (a capability this
        // process cannot send, #124), the caller still waits: answer it with that status alone.
        private static Status Answer(Endpoint endpoint, ref IpcRegisters registers, bool thenReceive)
        {
            var operation = thenReceive ? SyscallNumber.ReplyRecv : SyscallNumber.Reply;
            var status = Syscalls.Ipc(operation, endpoint.Handle, ref registers);
            if (status != Status.Ok)
            {
                registers = default;
                registers.Info = MessageInfo.Make((ulong)status, 0, 0);
                status = Syscalls.Ipc(operation, endpoint.Handle, ref registers);
            }

            return status;
        }
    }

    /// <summary>Each thread's IPC buffer (#46): one page, made and registered the first time the thread makes an IPC call.</summary>
    internal static unsafe class IpcBuffers
    {
        public static IpcBuffer* Current()
        {
            var record = Thread.CurrentRecord;
            if (record->IpcBuffer != 0)
                return (IpcBuffer*)record->IpcBuffer;
            var page = PageHeap.Allocate(1);
            if (page == 0)
            {
                Allocation.Collect();
                page = PageHeap.Allocate(1);
            }

            if (page == 0)
                return null;
            if (Syscalls.IpcBufferSet(page) != Status.Ok)
            {
                PageHeap.Free(page);
                return null;
            }

            record->IpcBuffer = page;
            return (IpcBuffer*)page;
        }

        // The message into the registers and the buffer.
        public static void Load(ref IpcWriter message, ulong label, IpcBuffer* buffer, ref IpcRegisters registers)
        {
            var count = message.WordCount;
            registers.Info = MessageInfo.Make(label, count, message.CapabilityCount);
            registers.Word0 = count > 0 ? message.Word(0) : 0;
            registers.Word1 = count > 1 ? message.Word(1) : 0;
            registers.Word2 = count > 2 ? message.Word(2) : 0;
            registers.Word3 = count > 3 ? message.Word(3) : 0;
            for (var i = IpcWire.RegisterWords; i < count; i++)
                buffer->Words[i - IpcWire.RegisterWords] = message.Word(i);
            for (var i = 0; i < message.CapabilityCount; i++)
                buffer->Capabilities[i] = message.Capability(i);
        }

        // What arrived, from the registers and the buffer.
        public static void Store(ref IpcRegisters registers, IpcBuffer* buffer, ref IpcReader message)
        {
            var count = MessageInfo.Words(registers.Info);
            var capabilities = MessageInfo.Capabilities(registers.Info);
            message.Reset(MessageInfo.Label(registers.Info), count, capabilities);
            if (count > 0)
                message.SetWord(0, registers.Word0);
            if (count > 1)
                message.SetWord(1, registers.Word1);
            if (count > 2)
                message.SetWord(2, registers.Word2);
            if (count > 3)
                message.SetWord(3, registers.Word3);
            for (var i = IpcWire.RegisterWords; i < count && i < IpcWire.MaxWords; i++)
                message.SetWord(i, buffer->Words[i - IpcWire.RegisterWords]);
            for (var i = 0; i < capabilities && i < IpcWire.MaxCapabilities; i++)
                message.SetCapability(i, buffer->Capabilities[i]);
        }
    }
}
