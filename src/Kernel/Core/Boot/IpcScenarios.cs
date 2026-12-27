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

        // user-ipc-generated (#46): a server and a client through the code the IPC generator wrote. The client ends the server
        // with its last call but one, so both must exit cleanly.
        [KernelAllocates]
        public static void Generated()
        {
            HalCpu.EnableInterrupts();
            var endpoint = new Endpoint();
            Start("ipcgen-server", endpoint, Rights.Receive, 0, out var server, out var serverThread);
            Start("ipcgen-client", endpoint, Rights.Send, GeneratedClientBadge, out var client, out var clientThread);
            endpoint.Release();
            var clientExit = UserProgram.Wait(client, clientThread);
            var serverExit = UserProgram.Wait(server, serverThread);
            if (!Clean(clientExit) || !Clean(serverExit))
                KernelStop.Fail("user-ipc-generated failed");
            KernelLog.WriteLine("user-ipc-generated: the client and the generated server both ended cleanly");
            KernelStop.Succeed();
        }

        // tests/UserPrograms/KernelTests/GeneratedIpcTests.ClientBadge.
        private const ulong GeneratedClientBadge = 0xC11E;

        public static void PingPong(bool deferred = false)
        {
            Scheduler.ForceDeferredHandOver = deferred;
            HalCpu.EnableInterrupts();
            var endpoint = new Endpoint();
            Start("pingpong-server", endpoint, Rights.Receive, 0, out var server, out var serverThread);
            Start("pingpong-client", endpoint, Rights.Send, ClientBadge, out var client, out var clientThread);

            // The hand-over window encloses the message window (#127): read before the first count and after the last, so
            // round trips between the two reads are never left out of the hand-overs while counted as messages.
            WaitForMessages(endpoint, WarmUpMessages);
            var start = HandOvers.Now();
            var startTime = (long)Clock.Nanoseconds;
            var startCount = HalCpu.LoadAcquire(ref endpoint.Messages);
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

            // Each client call and each forwarded one is a message. The groups are read once calls are flowing and again at the
            // end, while every process is still alive: a server starts up in its own time, which a loaded host stretches (#139).
            WaitForMessages(endpoint, 2 * LendWarmUpCalls);
            var clientStart = client.Group.RunTime;
            var firstStart = first.Group.RunTime;
            var secondStart = second.Group.RunTime;
            WaitForMessages(endpoint, 2 * LendCalls);
            var clientTime = client.Group.RunTime - clientStart;
            var firstTime = first.Group.RunTime - firstStart;
            var secondTime = second.Group.RunTime - secondStart;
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

        // user-lend-exit (#39, #40): a server exits while it holds its caller's entity, which comes back to the caller, whose
        // call ends with PeerDied.
        public static void LendingExit()
        {
            HalCpu.EnableInterrupts();
            var endpoint = new Endpoint();
            Start("lend-exit-client", endpoint, Rights.Send, ClientBadge, out var client, out var clientThread);
            Start("lend-exit-server", endpoint, Rights.Receive, 0, out var server, out var serverThread);
            endpoint.Release();
            var serverExit = UserProgram.Wait(server, serverThread);
            var clientExit = UserProgram.Wait(client, clientThread);
            if (!Clean(serverExit) || !Clean(clientExit))
                KernelStop.Fail("user-lend-exit: the caller's call did not end with PeerDied");
            KernelLog.WriteLine("user-lend-exit: the caller's entity came back and its call ended with PeerDied");
            KernelStop.Succeed();
        }

        // user-peer-died (#40): a call queued to a server that faults before receiving ends with PeerDied; then a server that
        // receives a second call without replying to the first drops the first.
        public static void PeerDied()
        {
            HalCpu.EnableInterrupts();
            var endpoint = new Endpoint();
            var go = new Notification();
            Start("pd-server", endpoint, Rights.Receive, 0, go, Rights.Wait, out var server, out var serverThread);
            Start("pd-client", endpoint, Rights.Send, ClientBadge, out var client, out var clientThread);
            while (!endpoint.HasSenders)
                Scheduler.Sleep(Millisecond);
            go.Signal(1);
            var serverExit = UserProgram.Wait(server, serverThread);
            var clientExit = UserProgram.Wait(client, clientThread);
            endpoint.Release();
            go.Release();
            if (serverExit.End != ProcessEnd.Faulted || !Clean(clientExit))
                KernelStop.Fail("user-peer-died: the queued call did not end with PeerDied");

            var drop = new Endpoint();
            Start("drop-server", drop, Rights.Receive, 0, out server, out serverThread);
            Start("drop-client", drop, Rights.Send, ClientBadge, out client, out clientThread);
            drop.Release();
            clientExit = UserProgram.Wait(client, clientThread);
            serverExit = UserProgram.Wait(server, serverThread);
            if (!Clean(serverExit) || !Clean(clientExit))
                KernelStop.Fail("user-peer-died: the dropped reply did not end its call");
            KernelLog.WriteLine("user-peer-died: calls to a dead server and a dropped reply ended with PeerDied");
            KernelStop.Succeed();
        }

        // user-kill (#40), on two CPUs, twice: a client is killed with threads waiting every way a thread can, two of them inside
        // calls that two servers hold, one blocked and one polling. The client ends, both entities are recalled and the servers
        // carry on in their own time; the second round ends with as many free frames as the first.
        public static void Kill()
        {
            if (Smp.Cpus.Count < 2)
                KernelStop.Fail("user-kill needs two CPUs");
            HalCpu.EnableInterrupts();
            ulong freeAfterFirst = 0;
            for (var round = 0; round < 2; round++)
            {
                var recalls = Scheduler.Recalls;
                var endpoint = new Endpoint();
                var first = new Notification();
                var second = new Notification();
                Start("death-server", endpoint, Rights.Receive, 0, first, Rights.Wait, out var one, out var oneThread);
                Start("death-server", endpoint, Rights.Receive, 0, second, Rights.Wait, out var two, out var twoThread);
                Start("death-client", endpoint, Rights.Send, ClientBadge, out var client, out var clientThread);
                WaitForMessages(endpoint, 2);
                Scheduler.Sleep(KillDelay);         // the client's other threads reach their waits

                client.Kill(new ProcessExit(ProcessEnd.Killed, ProcessFaults.KilledExitCode, default));
                var clientExit = UserProgram.Wait(client, clientThread);
                var ownTime = oneThread.Lender == null && oneThread.Entity == oneThread.OwnEntity
                    && twoThread.Lender == null && twoThread.Entity == twoThread.OwnEntity;
                var recalled = Scheduler.Recalls - recalls;
                first.Signal(1);
                second.Signal(1);
                var oneExit = UserProgram.Wait(one, oneThread);
                var twoExit = UserProgram.Wait(two, twoThread);
                endpoint.Release();
                first.Release();
                second.Release();

                KernelLog.Write("user-kill: round ");
                KernelLog.WriteDecimal((ulong)round);
                KernelLog.Write(", ");
                KernelLog.WriteDecimal((ulong)recalled);
                KernelLog.WriteLine(" entities recalled");
                if (clientExit.End != ProcessEnd.Killed || !Clean(oneExit) || !Clean(twoExit))
                    KernelStop.Fail("user-kill: a process did not end as expected");
                if (!ownTime || recalled != 2)
                    KernelStop.Fail("user-kill: the servers did not get their own entities back");
                if (round == 0)
                    freeAfterFirst = Mm.PhysicalMemory.FreeFrames;
                else if (Mm.PhysicalMemory.FreeFrames != freeAfterFirst)
                    KernelStop.Fail("user-kill: frames leaked");
            }

            KernelLog.WriteLine("user-kill: the killed client ended, both calls were recalled, and no frame leaked");
            KernelStop.Succeed();
        }

        // user-kill-storm (#145): one server answers calls without a pause, so it returns a loan (and may lose its CPU) between
        // taking a caller off the queue and taking that caller's entity. One client keeps it busy while others, their threads
        // queued behind it, are killed at varying moments. On one CPU the returned loan's owner runs at once, in that gap. A killed caller the server still holds must not be freed under it.
        public static void KillStorm()
        {
            HalCpu.EnableInterrupts();
            var endpoint = new Endpoint();
            Start("storm-server", endpoint, Rights.Receive, 0, out var server, out var serverThread);
            Start("storm-client", endpoint, Rights.Send, 0, out var busy, out var busyThread);
            for (var round = 0; round < StormRounds; round++)
            {
                Start("storm-client", endpoint, Rights.Send, 0, out var client, out var clientThread);
                Scheduler.Sleep(StormDelay + (round % StormSteps * StormStep));
                client.Kill(new ProcessExit(ProcessEnd.Killed, ProcessFaults.KilledExitCode, default));
                if (UserProgram.Wait(client, clientThread).End != ProcessEnd.Killed)
                    KernelStop.Fail("user-kill-storm: a client ended before it was killed");
            }

            busy.Kill(new ProcessExit(ProcessEnd.Killed, ProcessFaults.KilledExitCode, default));
            server.Kill(new ProcessExit(ProcessEnd.Killed, ProcessFaults.KilledExitCode, default));
            if (UserProgram.Wait(busy, busyThread).End != ProcessEnd.Killed || UserProgram.Wait(server, serverThread).End != ProcessEnd.Killed)
                KernelStop.Fail("user-kill-storm: the server or the busy client ended before it was killed");
            endpoint.Release();
            KernelLog.WriteLine("user-kill-storm: every client killed in the server's queue ended, and the server carried on");
            KernelStop.Succeed();
        }

        // user-kill-lend (#157): the same, with the server stopping halfway through taking each caller's entity, where a kill
        // used to put that entity in two run queues.
        public static void KillLend()
        {
            Scheduler.BorrowPause = Millisecond / 5;
            KillStorm();
        }

        // user-kill-chain (#170), with four CPUs: a server passes its clients' calls on to a second one, which stops between each answer and
        // giving back the clients' entity. A client that is killed just then must not leave the first server asleep, with its answer.
        public static void KillChain()
        {
            Scheduler.ReplyPause = Millisecond / 5;
            HalCpu.EnableInterrupts();
            var front = new Endpoint();
            var back = new Endpoint();
            Start("storm-server", back, Rights.Receive, 0, out var last, out var lastThread);
            Start("chain-server", front, Rights.Receive, 0, back, Rights.Send, out var middle, out var middleThread);
            for (var round = 0; round < StormRounds; round++)
            {
                Start("storm-client", front, Rights.Send, 0, out var client, out var clientThread);
                Scheduler.Sleep(StormDelay + (round % StormSteps * StormStep));
                client.Kill(new ProcessExit(ProcessEnd.Killed, ProcessFaults.KilledExitCode, default));
                if (UserProgram.Wait(client, clientThread).End != ProcessEnd.Killed)
                    KernelStop.Fail("user-kill-chain: a client ended before it was killed");
                CheckChain(front, back, round);
            }

            middle.Kill(new ProcessExit(ProcessEnd.Killed, ProcessFaults.KilledExitCode, default));
            last.Kill(new ProcessExit(ProcessEnd.Killed, ProcessFaults.KilledExitCode, default));
            if (UserProgram.Wait(middle, middleThread).End != ProcessEnd.Killed || UserProgram.Wait(last, lastThread).End != ProcessEnd.Killed)
                KernelStop.Fail("user-kill-chain: a server ended before it was killed");
            front.Release();
            back.Release();
            KernelLog.WriteLine("user-kill-chain: both servers carried on after every kill");
            KernelStop.Succeed();
        }

        // Calls still go through both servers.
        private static void CheckChain(Endpoint front, Endpoint back, int round)
        {
            Start("storm-client", front, Rights.Send, 0, out var client, out var thread);
            var before = HalCpu.LoadAcquire(ref back.Messages);
            var waited = 0L;
            while (HalCpu.LoadAcquire(ref back.Messages) < before + ChainCalls)
            {
                if (waited++ == ChainLimitMilliseconds)
                {
                    KernelLog.Write("user-kill-chain: after kill ");
                    KernelLog.WriteDecimal((ulong)round + 1);
                    KernelLog.WriteLine(" no call went through both servers");
                    KernelStop.Fail("user-kill-chain: a server never ran again");
                }

                Scheduler.Sleep(Millisecond);
            }

            client.Kill(new ProcessExit(ProcessEnd.Killed, ProcessFaults.KilledExitCode, default));
            UserProgram.Wait(client, thread);
        }

        private const long ChainCalls = 3;
        private const long ChainLimitMilliseconds = 5000;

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

        private static void Start(string role, Caps.KernelObject endpoint, Rights rights, ulong badge, out Process process, out KernelThread thread) =>
            Start(role, endpoint, rights, badge, null, Rights.None, out process, out thread);

        // With `extra`, if not null, as initial handle 4 (#40).
        private static void Start(string role, Caps.KernelObject endpoint, Rights rights, ulong badge, Caps.KernelObject extra, Rights extraRights,
            out Process process, out KernelThread thread)
        {
            var arguments = stackalloc byte[role.Length];
            for (var i = 0; i < role.Length; i++)
                arguments[i] = (byte)role[i];
            if (!UserProgram.Start("kernel-tests", arguments, role.Length, endpoint, rights, badge, extra, extraRights, out process, out thread, out _))
                KernelStop.Fail("ipc: could not start the test program");
        }

        private static bool Clean(in ProcessExit exit) => exit.End == ProcessEnd.Exited && exit.Code == 0;

        private const long LendCalls = 40;                      // tests/UserPrograms/KernelTests/LendingTests.Calls
        private const long LendWarmUpCalls = 10;
        private const int StormRounds = 120;
        private const long StormDelay = 10 * Millisecond;       // a client's threads are calling by then
        private const int StormSteps = 60;
        private const long StormStep = Millisecond / 7;         // so the kills meet the server at different points
        private const long KillDelay = 50 * Millisecond;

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
