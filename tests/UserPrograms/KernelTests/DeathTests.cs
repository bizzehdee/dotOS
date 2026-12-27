using System.Runtime.InteropServices;
using System.Threading;
using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.KernelTests
{
    /// <summary>
    /// Death handling (#40). The processes share the endpoint the kernel granted as initial handle 3; some also get a
    /// notification as handle 4, which the kernel signals.
    /// <list type="bullet">
    /// <item><c>pd-server</c> and <c>pd-client</c>: the client queues a Call carrying a memory object; the server, holding the
    /// endpoint's only Receive capability, faults before it receives. The call ends with PeerDied, the object is still the
    /// client's with its contents, and later calls fail at once.</item>
    /// <item><c>drop-server</c> and <c>drop-client</c>: the server receives two calls without replying in between; the first
    /// caller's reply is dropped (PeerDied), and the second is answered with the first's label.</item>
    /// <item><c>death-server</c> (two) and <c>death-client</c>: the client's threads wait every way a thread can, two of them
    /// inside calls the servers hold (one server blocked, one polling), until the kernel kills the client. Each server's reply
    /// then finds its caller gone.</item>
    /// <item><c>storm-server</c> and <c>storm-client</c> (#145): the server answers every call and send at once; each client's
    /// threads call and send without a pause until the kernel kills it.</item>
    /// <item><c>chain-server</c> (#170): passes each call on to a storm-server before it answers.</item>
    /// </list>
    /// </summary>
    internal static unsafe class DeathTests
    {
        public const ulong Hold = 1;
        public const ulong Poll = 2;
        private const int Shared = 3;
        private const int StormCallers = 4;
        private const int Extra = 4;
        private const ulong Pattern = 0xDEAD_0000_0000_0000;
        private const ulong NonBlocking = 1;

        // Null, but a writable static, so the compiler cannot prove it and drop the write (as Init's crash test does).
        private static ulong s_nowhere = 0;

        private static ulong s_endpoint;
        private static ulong s_done;
        private static ulong s_threadStatus;
        private static ulong s_threadWord;

        public static int PeerDiedServer()
        {
            Kernel.Call(SyscallNumber.NotifyWait, out _, Kernel.InitialHandle(Extra));
            Debug.Print("peer-died: the server faults before it receives");
            Volatile.Write(ref *(ulong*)s_nowhere, 1);
            return 1;
        }

        public static int PeerDiedClient()
        {
            var endpoint = Kernel.InitialHandle(Shared);
            var buffer = stackalloc ulong[IpcBuffer.Bytes / 8];
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.IpcBufferSet, out _, (ulong)buffer) == Status.Ok, "peer-died: IpcBufferSet failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemCreate, out var memory, 1) == Status.Ok, "peer-died: MemCreate failed");
            var address = TestThreads.MapSomewhere(memory, TestThreads.ReadWrite);
            ok &= Kernel.Check(address != 0, "peer-died: MemMap failed");
            if (!ok)
                return 1;

            var words = (ulong*)address;
            for (ulong i = 0; i < TestThreads.PageBytes / 8; i++)
                words[i] = Pattern | i;
            buffer[IpcBuffer.CapabilitiesOffset / 8] = memory;
            var status = Ipc.Call(endpoint, MessageInfo.Make(1, 0, 1), 0, 0, 0, 0, out _);
            ok &= Kernel.Check(status == Status.PeerDied, "peer-died: the queued call did not end with PeerDied");

            // Still this process's: unmapped when the message was prepared, and mapped again with its contents.
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapInfo, out _, memory) == Status.Ok, "peer-died: the memory object is gone");
            address = TestThreads.MapSomewhere(memory, (ulong)Rights.Read);
            ok &= Kernel.Check(address != 0, "peer-died: the memory object could not be mapped again");
            var intact = address != 0;
            for (ulong i = 0; intact && i < TestThreads.PageBytes / 8; i++)
                intact = ((ulong*)address)[i] == (Pattern | i);
            ok &= Kernel.Check(intact, "peer-died: the memory object's contents changed");

            ok &= Kernel.Check(Ipc.Call(endpoint, MessageInfo.Make(1, 0, 0), 0, 0, 0, 0, out _) == Status.PeerDied, "peer-died: a later Call did not fail at once");
            ok &= Kernel.Check(Ipc.Send(endpoint, MessageInfo.Make(1, 0, 0), 0, 0, 0, 0) == Status.PeerDied, "peer-died: a later Send did not fail at once");
            Debug.Print(ok ? "peer-died: the queued call ended with PeerDied, its memory object came back intact, later calls failed at once" : "peer-died: failed");
            return ok ? 0 : 1;
        }

        public static int DropServer()
        {
            var endpoint = Kernel.InitialHandle(Shared);
            var ok = Kernel.Check(Ipc.Receive(endpoint, out var first) == Status.Ok, "drop: the first receive failed");
            ok &= Kernel.Check(Ipc.Receive(endpoint, out _) == Status.Ok, "drop: the second receive failed");
            ok &= Kernel.Check(Ipc.Reply(MessageInfo.Make(0, 1, 0), MessageInfo.Label(first.Info), 0, 0, 0) == Status.Ok, "drop: the reply failed");
            return ok ? 0 : 1;
        }

        public static int DropClient()
        {
            s_endpoint = Kernel.InitialHandle(Shared);
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.NotificationCreate, out s_done) == Status.Ok, "drop: NotificationCreate failed");
            ok &= Kernel.Check(TestThreads.Start((ulong)(delegate* unmanaged<ulong, void>)&SecondCaller, 0), "drop: the second caller did not start");
            if (!ok)
                return 1;

            var status = Ipc.Call(s_endpoint, MessageInfo.Make(1, 0, 0), 0, 0, 0, 0, out var reply);
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotifyWait, out _, s_done) == Status.Ok, "drop: the second caller did not finish");

            // Whichever call the server received first was dropped; the other carries its label back.
            var other = (Status)s_threadStatus;
            var answered = status == Status.PeerDied ? other == Status.Ok && s_threadWord == 1
                : status == Status.Ok && other == Status.PeerDied && reply.Words[0] == 2;
            ok &= Kernel.Check(answered, "drop: the dropped and the answered call do not match");
            Debug.Print(ok ? "drop: the dropped reply ended its call with PeerDied, the other call was answered" : "drop: failed");
            return ok ? 0 : 1;
        }

        [UnmanagedCallersOnly]
        private static void SecondCaller(ulong unused)
        {
            s_threadStatus = (ulong)Ipc.Call(s_endpoint, MessageInfo.Make(2, 0, 0), 0, 0, 0, 0, out var reply);
            s_threadWord = reply.Words[0];
            Kernel.Call(SyscallNumber.NotifySignal, out _, s_done, 1);
            Kernel.Call(SyscallNumber.ThreadExit, out _, 0);
        }

        public static int DeathServer()
        {
            var release = Kernel.InitialHandle(Extra);
            var ok = Kernel.Check(Ipc.Receive(Kernel.InitialHandle(Shared), out var message) == Status.Ok, "death-server: the receive failed");
            var label = MessageInfo.Label(message.Info);
            if (label == Hold)
            {
                ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotifyWait, out _, release) == Status.Ok, "death-server: the wait failed");
            }
            else
            {
                while (Kernel.Call(SyscallNumber.NotifyWait, out _, release, NonBlocking) == Status.WouldBlock)
                {
                }
            }

            ok &= Kernel.Check(Ipc.Reply(MessageInfo.Make(label, 0, 0), 0, 0, 0, 0) == Status.Ok, "death-server: the dropped reply failed");
            ok &= Kernel.Check(Ipc.Reply(MessageInfo.Make(label, 0, 0), 0, 0, 0, 0) == Status.InvalidArgument, "death-server: a second reply was accepted");
            Debug.Print(ok ? "death-server: released, its reply to the killed caller dropped" : "death-server: failed");
            return ok ? 0 : 1;
        }

        public static int DeathClient()
        {
            s_endpoint = Kernel.InitialHandle(Shared);
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.EndpointCreate, out var own) == Status.Ok, "death-client: EndpointCreate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.EndpointCreate, out var unanswered) == Status.Ok, "death-client: EndpointCreate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotificationCreate, out var never) == Status.Ok, "death-client: NotificationCreate failed");
            ok &= TestThreads.Start((ulong)(delegate* unmanaged<ulong, void>)&Caller, Hold);
            ok &= TestThreads.Start((ulong)(delegate* unmanaged<ulong, void>)&Caller, Poll);
            ok &= TestThreads.Start((ulong)(delegate* unmanaged<ulong, void>)&Receiver, own);
            ok &= TestThreads.Start((ulong)(delegate* unmanaged<ulong, void>)&Waiter, never);
            ok &= TestThreads.Start((ulong)(delegate* unmanaged<ulong, void>)&InFlight, unanswered);
            Debug.Print(ok ? "death-client: every thread started" : "death-client: a thread did not start");
            Ipc.Receive(own, out _);
            Debug.Print("death-client: a wait that only the kill should end returned");
            return 1;
        }

        [UnmanagedCallersOnly]
        private static void Caller(ulong label)
        {
            Ipc.Call(s_endpoint, MessageInfo.Make(label, 0, 0), 0, 0, 0, 0, out _);
            Debug.Print("death-client: a call returned");
            Kernel.Call(SyscallNumber.ThreadExit, out _, 1);
        }

        [UnmanagedCallersOnly]
        private static void Receiver(ulong endpoint)
        {
            Ipc.Receive(endpoint, out _);
            Debug.Print("death-client: a receive returned");
            Kernel.Call(SyscallNumber.ThreadExit, out _, 1);
        }

        [UnmanagedCallersOnly]
        private static void Waiter(ulong notification)
        {
            Kernel.Call(SyscallNumber.NotifyWait, out _, notification);
            Debug.Print("death-client: a notification wait returned");
            Kernel.Call(SyscallNumber.ThreadExit, out _, 1);
        }

        public static int StormServer()
        {
            var endpoint = Kernel.InitialHandle(Shared);
            var status = Ipc.Receive(endpoint, out var message);
            while (status == Status.Ok)
                status = MessageInfo.Label(message.Info) == Poll ? Ipc.Receive(endpoint, out message)
                    : Ipc.ReplyReceive(endpoint, MessageInfo.Make(Hold, 0, 0), 0, 0, 0, 0, out message);
            Debug.Print("storm-server: a receive failed");
            return 1;
        }

        public static int ChainServer()
        {
            var endpoint = Kernel.InitialHandle(Shared);
            var next = Kernel.InitialHandle(Extra);
            var status = Ipc.Receive(endpoint, out var message);
            while (status == Status.Ok)
            {
                if (MessageInfo.Label(message.Info) == Poll)
                {
                    status = Ipc.Receive(endpoint, out message);
                    continue;
                }

                if (Ipc.Call(next, MessageInfo.Make(Hold, 0, 0), 0, 0, 0, 0, out _) != Status.Ok)
                {
                    Debug.Print("chain-server: the call it passed on failed");
                    return 1;
                }

                status = Ipc.ReplyReceive(endpoint, MessageInfo.Make(Hold, 0, 0), 0, 0, 0, 0, out message);
            }

            Debug.Print("chain-server: a receive failed");
            return 1;
        }

        public static int StormClient()
        {
            s_endpoint = Kernel.InitialHandle(Shared);
            for (var i = 0; i < StormCallers; i++)
            {
                if (!TestThreads.Start((ulong)(delegate* unmanaged<ulong, void>)&StormCaller, Hold))
                    return 1;
            }

            while (Ipc.Send(s_endpoint, MessageInfo.Make(Poll, 0, 0), 0, 0, 0, 0) == Status.Ok)
            {
            }

            return 1;
        }

        [UnmanagedCallersOnly]
        private static void StormCaller(ulong label)
        {
            while (Ipc.Call(s_endpoint, MessageInfo.Make(label, 0, 0), 0, 0, 0, 0, out _) == Status.Ok)
            {
            }

            Debug.Print("storm-client: a call failed");
            Kernel.Call(SyscallNumber.ThreadExit, out _, 1);
        }

        // A Call carrying a memory object to an endpoint nothing receives on: queued with it, and freed with the process.
        [UnmanagedCallersOnly]
        private static void InFlight(ulong endpoint)
        {
            var buffer = stackalloc ulong[IpcBuffer.Bytes / 8];
            if (Kernel.Call(SyscallNumber.IpcBufferSet, out _, (ulong)buffer) == Status.Ok
                && Kernel.Call(SyscallNumber.MemCreate, out var memory, 1) == Status.Ok)
            {
                buffer[IpcBuffer.CapabilitiesOffset / 8] = memory;
                Ipc.Call(endpoint, MessageInfo.Make(1, 0, 1), 0, 0, 0, 0, out _);
            }

            Debug.Print("death-client: the queued call returned");
            Kernel.Call(SyscallNumber.ThreadExit, out _, 1);
        }
    }
}
