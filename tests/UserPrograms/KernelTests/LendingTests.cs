using System.Threading;
using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.KernelTests
{
    /// <summary>
    /// Scheduling-context lending (#39). The processes share the endpoint the kernel granted as initial handle 3; the kernel
    /// reads their scheduling groups' run times, which these programs cannot see.
    /// <list type="bullet">
    /// <item><c>lend-server</c> (two of them): label 1 is forwarded as label 2 on the same endpoint, which reaches the other
    /// server, and answered with that reply's word; label 2 spins <see cref="SpinIterations"/> times and is answered with its
    /// word plus one; label 9 is answered and ends the server.</item>
    /// <item><c>lend-client</c>: <see cref="Calls"/> label-1 calls, each expecting its word plus one, then a label 9 for each server.</item>
    /// <item><c>lend-exit-server</c>: receives one call and exits without replying; <c>lend-exit-client</c> makes that call,
    /// which ends with PeerDied (#40).</item>
    /// </list>
    /// </summary>
    internal static unsafe class LendingTests
    {
        public const int Calls = 40;
        private const int SpinIterations = 1_000_000;
        private const int Shared = 3;
        private const ulong Forward = 1;
        private const ulong Work = 2;
        private const ulong Stop = 9;

        private static ulong s_spin;

        public static int Server()
        {
            var endpoint = Kernel.InitialHandle(Shared);
            var status = Ipc.Receive(endpoint, out var message);
            while (status == Status.Ok)
            {
                var label = MessageInfo.Label(message.Info);
                if (label == Stop)
                    break;

                ulong answer;
                if (label == Forward)
                {
                    if (Ipc.Call(endpoint, MessageInfo.Make(Work, 1, 0), message.Words[0], 0, 0, 0, out var reply) != Status.Ok)
                    {
                        Debug.Print("lend-server: the forwarded call failed");
                        return 1;
                    }

                    answer = reply.Words[0];
                }
                else
                {
                    for (var i = 0; i < SpinIterations; i++)
                        Volatile.Write(ref s_spin, Volatile.Read(ref s_spin) + 1);
                    answer = message.Words[0] + 1;
                }

                status = Ipc.ReplyReceive(endpoint, MessageInfo.Make(label, 1, 0), answer, 0, 0, 0, out message);
            }

            Ipc.Reply(MessageInfo.Make(Stop, 0, 0), 0, 0, 0, 0);
            return status == Status.Ok ? 0 : 1;
        }

        public static int Client()
        {
            var endpoint = Kernel.InitialHandle(Shared);
            var ok = true;
            for (ulong i = 0; i < Calls && ok; i++)
                ok = Ipc.Call(endpoint, MessageInfo.Make(Forward, 1, 0), i, 0, 0, 0, out var reply) == Status.Ok && reply.Words[0] == i + 1;

            for (var server = 0; server < 2; server++)
                ok &= Ipc.Call(endpoint, MessageInfo.Make(Stop, 0, 0), 0, 0, 0, 0, out _) == Status.Ok;
            Debug.Print(ok ? "lend: every nested call was answered" : "lend: a call failed");
            return ok ? 0 : 1;
        }

        public static int ExitServer()
        {
            var status = Ipc.Receive(Kernel.InitialHandle(Shared), out _);
            Debug.Print(status == Status.Ok ? "lend-exit: received the call, exiting without a reply" : "lend-exit: the receive failed");
            return status == Status.Ok ? 0 : 1;
        }

        public static int ExitClient()
        {
            var status = Ipc.Call(Kernel.InitialHandle(Shared), MessageInfo.Make(1, 0, 0), 0, 0, 0, 0, out _);
            Debug.Print(status == Status.PeerDied ? "lend-exit: the call ended with PeerDied" : "lend-exit: the call did not end with PeerDied");
            return status == Status.PeerDied ? 0 : 1;
        }
    }
}
