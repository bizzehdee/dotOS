using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.KernelTests
{
    /// <summary>
    /// IPC between two copies of this program (#35), sharing the endpoint the kernel granted as initial handle 3, the
    /// client's badged. Labels name the steps: 1 a Call with every word, 2 a Send, 3 a Call carrying a capability, 4 a Call
    /// after the client revoked it, 9 the end. The server checks what arrives and replies with what it found.
    /// </summary>
    internal static unsafe class IpcTests
    {
        private const ulong ClientBadge = 0x1234;
        private const int Shared = 3;

        public static int Server()
        {
            var endpoint = Kernel.InitialHandle(Shared);
            var buffer = stackalloc ulong[IpcBuffer.Bytes / 8];
            var ok = Kernel.Check(Ipc.Reply(0, 0, 0, 0, 0) == Status.InvalidArgument, "ipc-server: a Reply with no caller pending was accepted");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.IpcBufferSet, out _, (ulong)buffer) == Status.Ok, "ipc-server: IpcBufferSet failed");

            ulong transferred = 0;
            var status = Ipc.Receive(endpoint, out var message);
            while (status == Status.Ok)
            {
                var label = MessageInfo.Label(message.Info);
                ulong answer = 0;
                if (label == 1)
                {
                    // Every word intact, and the client's badge.
                    answer = message.Badge == ClientBadge && MessageInfo.Words(message.Info) == MessageInfo.MaxWords ? 1UL : 0;
                    for (var i = 0; i < 4; i++)
                        answer &= message.Words[i] == Pattern(i) ? 1UL : 0;
                    for (var i = 0; i < IpcBuffer.BufferWords; i++)
                        answer &= buffer[i] == Pattern(4 + i) ? 1UL : 0;
                }
                else if (label == 2)
                {
                    // A Send: nothing to reply to; receive the next message.
                    ok &= Kernel.Check(message.Words[0] == 0x5E4D, "ipc-server: the Send's word changed on the way");
                    status = Ipc.Receive(endpoint, out message);
                    continue;
                }
                else if (label == 3)
                {
                    // One capability: an endpoint the client made, with Send and Transfer only.
                    transferred = buffer[IpcBuffer.CapabilitiesOffset / 8];
                    answer = MessageInfo.Capabilities(message.Info) == 1 && Kernel.Call(SyscallNumber.CapInfo, out var info, transferred) == Status.Ok
                        && (ObjectType)(info & 0xFF) == ObjectType.Endpoint && (Rights)(info >> 8) == (Rights.Send | Rights.Transfer) ? 1UL : 0;
                }
                else if (label == 4)
                {
                    // The client revoked its original: the capability it gave is gone.
                    answer = Kernel.Call(SyscallNumber.CapInfo, out _, transferred) == Status.InvalidHandle ? 1UL : 0;
                }
                else if (label == 9)
                {
                    Ipc.Reply(MessageInfo.Make(9, 0, 0), 0, 0, 0, 0);
                    break;
                }

                // The reply: the answer, and every buffer word doubled.
                for (var i = 0; i < IpcBuffer.BufferWords; i++)
                    buffer[i] *= 2;
                status = Ipc.ReplyReceive(endpoint, MessageInfo.Make(label, MessageInfo.MaxWords, 0), answer, label, 0, 0, out message);
            }

            ok &= Kernel.Check(status == Status.Ok, "ipc-server: a receive failed");
            return ok ? 0 : 1;
        }

        public static int Client()
        {
            var endpoint = Kernel.InitialHandle(Shared);
            var buffer = stackalloc ulong[IpcBuffer.Bytes / 8];

            // Refused before anything is sent: more than 4 words with no buffer, counts out of range.
            var ok = Kernel.Check(Ipc.Send(endpoint, MessageInfo.Make(1, 5, 0), 0, 0, 0, 0) == Status.InvalidArgument, "ipc-client: 5 words with no buffer were accepted");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.IpcBufferSet, out _, (ulong)buffer) == Status.Ok, "ipc-client: IpcBufferSet failed");
            ok &= Kernel.Check(Ipc.Send(endpoint, MessageInfo.Make(1, MessageInfo.MaxWords + 1, 0), 0, 0, 0, 0) == Status.InvalidArgument, "ipc-client: 133 words were accepted");
            ok &= Kernel.Check(Ipc.Send(endpoint, MessageInfo.Make(1, 0, 5), 0, 0, 0, 0) == Status.InvalidArgument, "ipc-client: 5 capabilities were accepted");

            // 1: every word there and back.
            for (var i = 0; i < IpcBuffer.BufferWords; i++)
                buffer[i] = Pattern(4 + i);
            var status = Ipc.Call(endpoint, MessageInfo.Make(1, MessageInfo.MaxWords, 0), Pattern(0), Pattern(1), Pattern(2), Pattern(3), out var reply);
            ok &= Kernel.Check(status == Status.Ok && reply.Words[0] == 1, "ipc-client: the server did not get every word and the badge");
            ok &= Kernel.Check(MessageInfo.Label(reply.Info) == 1 && reply.Words[1] == 1 && reply.Badge == 0, "ipc-client: the reply's registers are wrong");
            var doubled = true;
            for (var i = 0; i < IpcBuffer.BufferWords; i++)
                doubled &= buffer[i] == Pattern(4 + i) * 2;
            ok &= Kernel.Check(doubled, "ipc-client: the reply's buffer words are wrong");

            // 2: a Send, no reply.
            ok &= Kernel.Check(Ipc.Send(endpoint, MessageInfo.Make(2, 1, 0), 0x5E4D, 0, 0, 0) == Status.Ok, "ipc-client: the Send failed");

            // A capability without Transfer is refused before it is sent.
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.EndpointCreate, out var mine) == Status.Ok, "ipc-client: EndpointCreate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapDuplicate, out var noTransfer, mine, (ulong)Rights.Send) == Status.Ok, "ipc-client: a duplicate failed");
            buffer[IpcBuffer.CapabilitiesOffset / 8] = noTransfer;
            ok &= Kernel.Check(Ipc.Call(endpoint, MessageInfo.Make(3, 0, 1), 0, 0, 0, 0, out _) == Status.MissingRights, "ipc-client: a capability without Transfer was sent");

            // 3: a duplicate with Send and Transfer only, transferred: the server gets exactly those rights.
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapDuplicate, out var given, mine, (ulong)(Rights.Send | Rights.Transfer)) == Status.Ok, "ipc-client: a duplicate failed");
            buffer[IpcBuffer.CapabilitiesOffset / 8] = given;
            status = Ipc.Call(endpoint, MessageInfo.Make(3, 0, 1), 0, 0, 0, 0, out reply);
            ok &= Kernel.Check(status == Status.Ok && reply.Words[0] == 1, "ipc-client: the server did not receive an endpoint with exactly Send and Transfer");

            // 4: revoke the original; the server's copy, a grandchild of it, must be gone.
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapRevoke, out _, mine) == Status.Ok, "ipc-client: the revoke failed");
            status = Ipc.Call(endpoint, MessageInfo.Make(4, 0, 0), 0, 0, 0, 0, out reply);
            ok &= Kernel.Check(status == Status.Ok && reply.Words[0] == 1, "ipc-client: the server's capability survived the revoke");

            status = Ipc.Call(endpoint, MessageInfo.Make(9, 0, 0), 0, 0, 0, 0, out reply);
            ok &= Kernel.Check(status == Status.Ok && MessageInfo.Label(reply.Info) == 9, "ipc-client: the last call failed");
            Debug.Print(ok ? "ipc: words, badge, replies and a capability crossed processes, its revoke reached the server" : "ipc: failed");
            return ok ? 0 : 1;
        }

        public static int PingServer()
        {
            var endpoint = Kernel.InitialHandle(Shared);
            var status = Ipc.Receive(endpoint, out var message);
            while (status == Status.Ok && MessageInfo.Label(message.Info) != 9)
                status = Ipc.ReplyReceive(endpoint, MessageInfo.Make(1, 1, 0), message.Words[0] + 1, 0, 0, 0, out message);
            Ipc.Reply(MessageInfo.Make(9, 0, 0), 0, 0, 0, 0);
            return status == Status.Ok ? 0 : 1;
        }

        // More round trips than the kernel times (1,000 warm-up and 100,000 timed), so the timing ends while it still runs.
        public static int PingClient()
        {
            var endpoint = Kernel.InitialHandle(Shared);
            ulong value = 0;
            var ok = true;
            for (var i = 0; i < 120_000 && ok; i++)
            {
                ok = Ipc.Call(endpoint, MessageInfo.Make(1, 1, 0), value, 0, 0, 0, out var reply) == Status.Ok && reply.Words[0] == value + 1;
                value++;
            }

            Ipc.Call(endpoint, MessageInfo.Make(9, 0, 0), 0, 0, 0, 0, out _);
            Debug.Print(ok ? "pingpong: every reply was the request plus one" : "pingpong: a round trip failed");
            return ok ? 0 : 1;
        }

        private static ulong Pattern(int i) => 0xA5A5_0000_0000_0000UL | ((ulong)(uint)i << 8) | (uint)i;
    }

    /// <summary>The IPC calls, through the runtime's stub, which hands back all seven result registers.</summary>
    internal static unsafe class Ipc
    {
        public static Status Send(ulong endpoint, ulong info, ulong w0, ulong w1, ulong w2, ulong w3) =>
            Raw(SyscallNumber.Send, endpoint, info, w0, w1, w2, w3, out _);

        public static Status Call(ulong endpoint, ulong info, ulong w0, ulong w1, ulong w2, ulong w3, out Message reply) =>
            Raw(SyscallNumber.Call, endpoint, info, w0, w1, w2, w3, out reply);

        public static Status Receive(ulong endpoint, out Message message) =>
            Raw(SyscallNumber.Recv, endpoint, 0, 0, 0, 0, 0, out message);

        public static Status Reply(ulong info, ulong w0, ulong w1, ulong w2, ulong w3) =>
            Raw(SyscallNumber.Reply, 0, info, w0, w1, w2, w3, out _);

        public static Status ReplyReceive(ulong endpoint, ulong info, ulong w0, ulong w1, ulong w2, ulong w3, out Message message) =>
            Raw(SyscallNumber.ReplyRecv, endpoint, info, w0, w1, w2, w3, out message);

        private static Status Raw(SyscallNumber number, ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5, out Message message)
        {
            var registers = stackalloc ulong[7];
            registers[0] = (ulong)number;
            registers[1] = a0;
            registers[2] = a1;
            registers[3] = a2;
            registers[4] = a3;
            registers[5] = a4;
            registers[6] = a5;
            var status = Syscalls.Raw(registers);
            message = default;
            message.Badge = registers[1];
            message.Info = registers[2];
            for (var i = 0; i < 4; i++)
                message.Words[i] = registers[3 + i];
            return status;
        }
    }

    internal unsafe struct Message
    {
        public ulong Badge;
        public ulong Info;
        public fixed ulong Words[4];
    }
}
