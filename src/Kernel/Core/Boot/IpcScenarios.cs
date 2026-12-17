using DotKernel.Abi;
using DotKernel.Core.Debug;
using DotKernel.Core.Ipc;
using DotKernel.Core.Threading;
using DotKernel.Core.Time;

namespace DotKernel.Core.Boot
{
    // IPC between two processes of tests/UserPrograms/KernelTests (#35). The kernel makes an endpoint and grants it to a
    // server and a client as their fourth initial handle, the client's with a badge.
    // user-ipc: messages, replies, a capability transfer and its revocation across the processes, and refused calls.
    // ipc-pingpong: Call/ReplyRecv round trips, timed from the endpoint's message count (one per Call) after a warm-up.
    [KernelAllocates]
    internal static unsafe class IpcScenarios
    {
        public const ulong ClientBadge = 0x1234;
        private const long Millisecond = 1_000_000;
        // Messages delivered through the endpoint: one per Call. A Reply goes to its caller, not through the endpoint, so a
        // round trip counts once.
        private const long WarmUpMessages = 1_000;
        private const long TimedMessages = 100_000;

        public static void Messages()
        {
            HalCpu.EnableInterrupts();
            var endpoint = new Endpoint();
            Start("ipc-server", endpoint, Rights.Receive | Rights.Send, 0, out var server, out var serverThread);
            Start("ipc-client", endpoint, Rights.Send, ClientBadge, out var client, out var clientThread);
            endpoint.Release();
            var clientExit = UserProgram.Wait(client, clientThread);
            var serverExit = UserProgram.Wait(server, serverThread);
            if (!Clean(clientExit) || !Clean(serverExit))
                KernelStop.Fail("user-ipc failed");
            KernelStop.Succeed();
        }

        public static void PingPong()
        {
            HalCpu.EnableInterrupts();
            var endpoint = new Endpoint();
            Start("pingpong-server", endpoint, Rights.Receive, 0, out var server, out var serverThread);
            Start("pingpong-client", endpoint, Rights.Send, ClientBadge, out var client, out var clientThread);

            WaitForMessages(endpoint, WarmUpMessages);
            var startTime = (long)Clock.Nanoseconds;
            var startCount = HalCpu.LoadAcquire(ref endpoint.Messages);
            WaitForMessages(endpoint, startCount + TimedMessages);
            var endTime = (long)Clock.Nanoseconds;
            var endCount = HalCpu.LoadAcquire(ref endpoint.Messages);
            endpoint.Release();

            var roundTrips = endCount - startCount;
            KernelLog.Write("ipc-pingpong: ");
            KernelLog.WriteDecimal((ulong)((endTime - startTime) / roundTrips));
            KernelLog.Write(" ns per Call/ReplyRecv round trip over ");
            KernelLog.WriteDecimal((ulong)roundTrips);
            KernelLog.WriteLine(" round trips");

            var clientExit = UserProgram.Wait(client, clientThread);
            var serverExit = UserProgram.Wait(server, serverThread);
            if (!Clean(clientExit) || !Clean(serverExit))
                KernelStop.Fail("ipc-pingpong failed");
            KernelStop.Succeed();
        }

        private static void WaitForMessages(Endpoint endpoint, long count)
        {
            while (HalCpu.LoadAcquire(ref endpoint.Messages) < count)
                Scheduler.Sleep(Millisecond);
        }

        private static void Start(string role, Endpoint endpoint, Rights rights, ulong badge, out Process process, out KernelThread thread)
        {
            var arguments = stackalloc byte[role.Length];
            for (var i = 0; i < role.Length; i++)
                arguments[i] = (byte)role[i];
            if (!UserProgram.Start("kernel-tests", arguments, role.Length, endpoint, rights, badge, out process, out thread, out _))
                KernelStop.Fail("ipc: could not start the test program");
        }

        private static bool Clean(in ProcessExit exit) => exit.End == ProcessEnd.Exited && exit.Code == 0;
    }
}
