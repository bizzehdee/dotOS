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
    // ipc-pingpong: Call/ReplyRecv round trips, timed from the endpoint's message count (one per Call) after a warm-up, with
    // how the caller's scheduling entity changed hands (#39); ipc-pingpong-deferred: the same with every call's hand-over deferred.
    // user-lend and user-lend-exit: scheduling-context lending (#39), checked from the processes' scheduling groups.
    [KernelAllocates]
    internal static unsafe class IpcScenarios
    {
        public const ulong ClientBadge = 0x1234;
        public const ulong SignallerBadge = 0x100;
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

        public static void PingPong(bool deferred = false)
        {
            Scheduler.ForceDeferredHandOver = deferred;
            HalCpu.EnableInterrupts();
            var endpoint = new Endpoint();
            Start("pingpong-server", endpoint, Rights.Receive, 0, out var server, out var serverThread);
            Start("pingpong-client", endpoint, Rights.Send, ClientBadge, out var client, out var clientThread);

            WaitForMessages(endpoint, WarmUpMessages);
            var startTime = (long)Clock.Nanoseconds;
            var startCount = HalCpu.LoadAcquire(ref endpoint.Messages);
            var start = HandOvers.Now();
            WaitForMessages(endpoint, startCount + TimedMessages);
            var endTime = (long)Clock.Nanoseconds;
            var endCount = HalCpu.LoadAcquire(ref endpoint.Messages);
            var handOvers = HandOvers.Now().Since(start);
            endpoint.Release();

            var roundTrips = endCount - startCount;
            KernelLog.Write("ipc-pingpong: ");
            KernelLog.WriteDecimal((ulong)((endTime - startTime) / roundTrips));
            KernelLog.Write(" ns per Call/ReplyRecv round trip over ");
            KernelLog.WriteDecimal((ulong)roundTrips);
            KernelLog.WriteLine(" round trips");
            handOvers.Write("ipc-pingpong");

            var clientExit = UserProgram.Wait(client, clientThread);
            var serverExit = UserProgram.Wait(server, serverThread);
            if (!Clean(clientExit) || !Clean(serverExit))
                KernelStop.Fail("ipc-pingpong failed");
            KernelStop.Succeed();
        }

        // user-lend (#39): a client on CPU 0 makes nested calls through two servers on CPU 1, the inner one spinning. The client
        // starts first, so its first call is queued before any server receives. Every call's time must be the client's.
        public static void Lending()
        {
            if (Smp.Cpus.Count < 2)
                KernelStop.Fail("user-lend needs two CPUs");
            HalCpu.EnableInterrupts();
            var start = HandOvers.Now();
            var endpoint = new Endpoint();
            Start("lend-client", endpoint, Rights.Send, ClientBadge, out var client, out var clientThread);
            Scheduler.SetAffinity(clientThread, 1UL << 0);
            Scheduler.Sleep(50 * Millisecond);
            Start("lend-server", endpoint, Rights.Receive | Rights.Send, 0, out var first, out var firstThread);
            Scheduler.SetAffinity(firstThread, 1UL << 1);
            Start("lend-server", endpoint, Rights.Receive | Rights.Send, 0, out var second, out var secondThread);
            Scheduler.SetAffinity(secondThread, 1UL << 1);

            // Each client call and each forwarded one is a message; read the groups while every process is still alive.
            WaitForMessages(endpoint, 2 * LendCalls);
            var clientTime = client.Group.RunTime;
            var firstTime = first.Group.RunTime;
            var secondTime = second.Group.RunTime;
            endpoint.Release();
            var clientExit = UserProgram.Wait(client, clientThread);
            var firstExit = UserProgram.Wait(first, firstThread);
            var secondExit = UserProgram.Wait(second, secondThread);
            var handOvers = HandOvers.Now().Since(start);

            KernelLog.Write("user-lend: run time client ");
            KernelLog.WriteDecimal((ulong)clientTime);
            KernelLog.Write(" ns, servers ");
            KernelLog.WriteDecimal((ulong)firstTime);
            KernelLog.Write(" ns and ");
            KernelLog.WriteDecimal((ulong)secondTime);
            KernelLog.WriteLine(" ns");
            handOvers.Write("user-lend");
            if (!Clean(clientExit) || !Clean(firstExit) || !Clean(secondExit))
                KernelStop.Fail("user-lend: a process failed");
            if (clientTime * 10 < (clientTime + firstTime + secondTime) * 9)
                KernelStop.Fail("user-lend: the servers' time was not charged to the client");
            if (handOvers.Direct == 0 || handOvers.Placed == 0 || handOvers.Taken == 0)
                KernelStop.Fail("user-lend: a hand-over path was not used");
            KernelLog.WriteLine("user-lend: the calls ran in the client's time");
            KernelStop.Succeed();
        }

        // user-lend-exit (#39): a server exits while it holds its caller's entity, which must come back to the caller. The caller
        // stays blocked: completing its call with PeerDied is #40.
        public static void LendingExit()
        {
            HalCpu.EnableInterrupts();
            var endpoint = new Endpoint();
            Start("lend-exit-client", endpoint, Rights.Send, ClientBadge, out var client, out var clientThread);
            Start("lend-exit-server", endpoint, Rights.Receive, 0, out var server, out var serverThread);
            endpoint.Release();
            var serverExit = UserProgram.Wait(server, serverThread);

            var entity = clientThread.Entity;
            var back = entity == clientThread.OwnEntity && entity.Runner == clientThread && !entity.IsQueued
                && entity.Group == client.Group && clientThread.State == ThreadState.Blocked;
            if (!Clean(serverExit) || !back)
                KernelStop.Fail("user-lend-exit: the caller's entity did not come back");
            KernelLog.WriteLine("user-lend-exit: the caller holds its own entity again and still waits");
            KernelStop.Succeed();
        }

        // user-notify (#36): a waiter and a badged signaller sharing a notification.
        public static void Notifications()
        {
            HalCpu.EnableInterrupts();
            var notification = new Notification();
            Start("notify-waiter", notification, Rights.Wait, 0, out var waiter, out var waiterThread);
            Start("notify-signaller", notification, Rights.Signal, SignallerBadge, out var signaller, out var signallerThread);
            notification.Release();
            var signallerExit = UserProgram.Wait(signaller, signallerThread);
            var waiterExit = UserProgram.Wait(waiter, waiterThread);
            if (!Clean(signallerExit) || !Clean(waiterExit))
                KernelStop.Fail("user-notify failed");
            KernelStop.Succeed();
        }

        // user-irq (#36): the serial port's receive interrupt, as an IrqHandler the process binds to a notification. The test
        // types into the serial port once the process says it waits. The kernel drains the UART afterwards.
        public static void Interrupts()
        {
            if (!DotKernel.Core.Interrupts.InterruptStartup.TryStartSerialReceive(out var line))
                KernelStop.Fail("user-irq: no serial receive interrupt on this platform");
            HalCpu.EnableInterrupts();
            var handler = new IrqHandler(line);
            Start("irq", handler, Rights.Bind, 0, out var process, out var thread);
            var exit = UserProgram.Wait(process, thread);
            var delivered = HalCpu.LoadAcquire(ref handler.Signals);
            handler.Release();
            while (HalPlatform.TryReadSerial(out _))
            {
            }

            KernelLog.Write("user-irq: ");
            KernelLog.WriteDecimal((ulong)delivered);
            KernelLog.Write(" interrupts on line ");
            KernelLog.WriteDecimal(line.Number);
            KernelLog.WriteLine(" delivered as notifications");
            if (!Clean(exit) || delivered == 0)
                KernelStop.Fail("user-irq failed");
            KernelStop.Succeed();
        }

        // user-memory (#37): a memory object moved from one process to the other over an endpoint. Run twice: the second
        // round must end with as many free frames as the first.
        public static void Memory()
        {
            HalCpu.EnableInterrupts();
            ulong freeAfterFirst = 0;
            for (var round = 0; round < 2; round++)
            {
                var endpoint = new Endpoint();
                Start("mem-receiver", endpoint, Rights.Receive, 0, out var receiver, out var receiverThread);
                Start("mem-sender", endpoint, Rights.Send, 0, out var sender, out var senderThread);
                endpoint.Release();
                var senderExit = UserProgram.Wait(sender, senderThread);
                var receiverExit = UserProgram.Wait(receiver, receiverThread);
                if (!Clean(senderExit) || !Clean(receiverExit))
                    KernelStop.Fail("user-memory failed");
                if (round == 0)
                    freeAfterFirst = Mm.PhysicalMemory.FreeFrames;
                else if (Mm.PhysicalMemory.FreeFrames != freeAfterFirst)
                    KernelStop.Fail("user-memory: frames leaked");
            }

            KernelLog.WriteLine("user-memory: free frames equal after both rounds");
            KernelStop.Succeed();
        }

        private static void WaitForMessages(Endpoint endpoint, long count)
        {
            while (HalCpu.LoadAcquire(ref endpoint.Messages) < count)
                Scheduler.Sleep(Millisecond);
        }

        private static void Start(string role, Caps.KernelObject endpoint, Rights rights, ulong badge, out Process process, out KernelThread thread)
        {
            var arguments = stackalloc byte[role.Length];
            for (var i = 0; i < role.Length; i++)
                arguments[i] = (byte)role[i];
            if (!UserProgram.Start("kernel-tests", arguments, role.Length, endpoint, rights, badge, out process, out thread, out _))
                KernelStop.Fail("ipc: could not start the test program");
        }

        private static bool Clean(in ProcessExit exit) => exit.End == ProcessEnd.Exited && exit.Code == 0;

        private const long LendCalls = 40;      // tests/UserPrograms/KernelTests/LendingTests.Calls

        // The scheduler's hand-over counters (#39), and their change over a window.
        private struct HandOvers
        {
            public long Direct;
            public long Placed;
            public long Deferred;
            public long Taken;

            public static HandOvers Now() => new()
            {
                Direct = Scheduler.DirectHandOvers,
                Placed = Scheduler.PlacedHandOvers,
                Deferred = Scheduler.DeferredHandOvers,
                Taken = Scheduler.TakenHandOvers,
            };

            public readonly HandOvers Since(in HandOvers start) => new()
            {
                Direct = Direct - start.Direct,
                Placed = Placed - start.Placed,
                Deferred = Deferred - start.Deferred,
                Taken = Taken - start.Taken,
            };

            public readonly void Write(string scenario)
            {
                KernelLog.Write(scenario);
                KernelLog.Write(": hand-overs ");
                KernelLog.WriteDecimal((ulong)Direct);
                KernelLog.Write(" direct, ");
                KernelLog.WriteDecimal((ulong)Placed);
                KernelLog.Write(" placed, ");
                KernelLog.WriteDecimal((ulong)Deferred);
                KernelLog.Write(" deferred, ");
                KernelLog.WriteDecimal((ulong)Taken);
                KernelLog.WriteLine(" taken");
            }
        }
    }
}
