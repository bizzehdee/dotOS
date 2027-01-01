using DotKernel.Core.Debug;
using DotKernel.Core.Elf;
using DotOS.Abi;
using DotKernel.Core.Threading;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Boot
{
    // The M7 scenarios that run tests/UserPrograms/KernelTests from the initrd, one test per argument (#33 on). Each test
    // prints what it checked and exits with 0 when everything held; the scenario ends boot with success only then.
    internal static unsafe class KernelTestScenarios
    {
        // user-quota's root quota (#38): small, so runaway allocation reaches the limit quickly.
        private const ulong QuotaTestMemory = 16UL * 1024 * 1024;
        private const ulong QuotaTestThreads = 16;
        private const uint QuotaTestCapabilities = 256;

        public static void Run(string test)
        {
            HalCpu.EnableInterrupts();
            RunOne(test, 0, 0, 0);
            KernelStop.Succeed();
        }

        // user-spawn (#115): and the kernel made every executable mapping's code visible to instruction fetch before it existed
        // (#116): the program's one executable segment, its own page made executable, and each of its two children's.
        public static void Spawn()
        {
            HalCpu.EnableInterrupts();
            var before = Mm.InstructionCache.Synchronisations;
            RunOne("spawn", 0, 0, 0);
            if (Mm.InstructionCache.Synchronisations - before != SpawnCodeMappings)
                KernelStop.Fail("user-spawn: an executable mapping was made without synchronising instruction fetch");
            KernelLog.WriteLine("user-spawn: instruction fetch was synchronised for each executable mapping");
            KernelStop.Succeed();
        }

        private const long SpawnCodeMappings = 4;

        // user-quota (#38): the quota test twice, under a small root quota, with as many free frames after the second
        // round as after the first; then another test in a fresh process, to show the rest of the system is unaffected.
        public static void Quota()
        {
            HalCpu.EnableInterrupts();
            ulong freeAfterFirst = 0;
            for (var round = 0; round < 2; round++)
            {
                RunOne("quota", QuotaTestMemory, QuotaTestThreads, QuotaTestCapabilities);
                if (round == 0)
                    freeAfterFirst = Mm.PhysicalMemory.FreeFrames;
                else if (Mm.PhysicalMemory.FreeFrames != freeAfterFirst)
                    KernelStop.Fail("user-quota: frames leaked");
            }

            RunOne("caps", 0, 0, 0);
            KernelLog.WriteLine("user-quota: free frames equal after both rounds, and the next process ran");
            KernelStop.Succeed();
        }

        // user-runtime (#42): the runtime test twice, with as many free frames after the second round as after the first,
        // its arguments split by the runtime; then a thread's stack overflow, which must hit its guard page and kill only
        // that process.
        public static void Runtime()
        {
            HalCpu.EnableInterrupts();
            ulong freeAfterFirst = 0;
            for (var round = 0; round < 2; round++)
            {
                RunOne("runtime alpha  beta", 0, 0, 0);
                if (round == 0)
                    freeAfterFirst = Mm.PhysicalMemory.FreeFrames;
                else if (Mm.PhysicalMemory.FreeFrames != freeAfterFirst)
                    KernelStop.Fail("user-runtime: frames leaked");
            }

            var exit = Start("runtime-overflow", 0, 0, 0);
            if (exit.End != ProcessEnd.Faulted || exit.Trap.Kind != TrapKind.MemoryFault)
                KernelStop.Fail("user-runtime: a thread's stack overflow did not end in a memory fault");
            KernelLog.WriteLine("user-runtime: free frames equal after both rounds, and a thread's stack overflow killed its process");
            KernelStop.Succeed();
        }

        // user-gc (#43): the collector test twice, with as many free frames after the second round as after the first.
        public static void Gc()
        {
            HalCpu.EnableInterrupts();
            ulong freeAfterFirst = 0;
            for (var round = 0; round < 2; round++)
            {
                RunOne("gc", 0, 0, 0);
                if (round == 0)
                    freeAfterFirst = Mm.PhysicalMemory.FreeFrames;
                else if (Mm.PhysicalMemory.FreeFrames != freeAfterFirst)
                    KernelStop.Fail("user-gc: frames leaked");
            }

            // With less than the collector waits for by itself (#160).
            RunOne("gc-short", 5UL * 1024 * 1024, 0, 0);
            // Threads with blocks of their own (#230).
            RunOne("gc-interrupted", 0, 0, 0);
            RunOne("gc-many", 16UL * 1024 * 1024, 0, 0);
            KernelLog.WriteLine("user-gc: free frames equal after both rounds");
            KernelStop.Succeed();
        }

        // user-gc-stress and user-gc-stress-long (#43): the GC stress test for `seconds`, then a stop signalled through the
        // notification it gets as its fourth initial handle. user-suspend-stress runs `test` suspend-stress the same way.
        [KernelAllocates]
        public static void GcStress(long seconds, string test = "gc-stress")
        {
            HalCpu.EnableInterrupts();
            var arguments = stackalloc byte[test.Length];
            for (var i = 0; i < test.Length; i++)
                arguments[i] = (byte)test[i];
            var stop = new Ipc.Notification();
            if (!UserProgram.Start("kernel-tests", arguments, test.Length, stop, Rights.Wait, 0, out var process, out var thread, out var error))
            {
                KernelLog.Write("kernel-tests: could not load: ");
                KernelLog.WriteLine(ElfLoadErrors.Describe(error));
                KernelStop.Fail("kernel-tests failed");
            }

            Scheduler.Sleep(seconds * 1_000_000_000L);
            stop.Signal(1);
            var exit = UserProgram.Wait(process, thread);
            stop.Release();
            if (exit.End != ProcessEnd.Exited || exit.Code != 0)
            {
                KernelLog.Write("kernel-tests: stress test ended with code ");
                KernelLog.WriteDecimal(exit.Code);
                KernelLog.WriteLine(exit.End == ProcessEnd.Faulted ? ", killed by a fault" : "");
                KernelStop.Fail("the stress test failed");
            }

            KernelLog.Write("kernel-tests: ");
            KernelLog.Write(test);
            KernelLog.WriteLine(" held for its whole run");
            KernelStop.Succeed();
        }

        // user-kill-suspended: 20 processes, each killed by a fault while it holds suspensions on two of its own threads,
        // one spinning and one blocked; every one must be reclaimed, with as many free frames after the last as after the
        // first.
        public static void KillSuspended()
        {
            HalCpu.EnableInterrupts();
            ulong freeAfterFirst = 0;
            for (var round = 0; round < 20; round++)
            {
                var exit = Start("kill-suspended", 0, 0, 0);
                if (exit.End != ProcessEnd.Faulted)
                    KernelStop.Fail("user-kill-suspended: the process did not end by its fault");
                KernelLog.Write("user-kill-suspended: free frames after round ");
                KernelLog.WriteDecimal((ulong)round);
                KernelLog.Write(": ");
                KernelLog.WriteDecimal(Mm.PhysicalMemory.FreeFrames);
                KernelLog.WriteLine();
                if (round == 0)
                    freeAfterFirst = Mm.PhysicalMemory.FreeFrames;
                else if (round == 19 && Mm.PhysicalMemory.FreeFrames != freeAfterFirst)
                    KernelStop.Fail("user-kill-suspended: frames leaked");
            }

            KernelLog.WriteLine("user-kill-suspended: 20 processes killed while suspending their own threads were reclaimed");
            KernelStop.Succeed();
        }

        // user-bcl (#44): the BCL test twice, with no frames leaked; the crypto library's vectors (#108); a string's hash in two processes (the integration test
        // compares them); then a thread's unhandled failure and a thread's ProcessExit(7), each of which must end its whole
        // process while its main thread waits for ever.
        public static void Bcl()
        {
            HalCpu.EnableInterrupts();
            ulong freeAfterFirst = 0;
            for (var round = 0; round < 2; round++)
            {
                RunOne("bcl", 0, 0, 0);
                if (round == 0)
                    freeAfterFirst = Mm.PhysicalMemory.FreeFrames;
                else if (Mm.PhysicalMemory.FreeFrames != freeAfterFirst)
                    KernelStop.Fail("user-bcl: frames leaked");
            }

            RunOne("crypto", 0, 0, 0);
            RunOne("bcl-hash", 0, 0, 0);
            RunOne("bcl-hash", 0, 0, 0);
            var failed = Start("exit-failure", 0, 0, 0);
            if (failed.End != ProcessEnd.Exited || failed.Code != 255)
                KernelStop.Fail("user-bcl: an unhandled failure did not end its process with 255");
            var exited = Start("exit-code", 0, 0, 0);
            if (exited.End != ProcessEnd.Exited || exited.Code != 7)
                KernelStop.Fail("user-bcl: ProcessExit(7) did not end its process with 7");
            KernelLog.WriteLine("user-bcl: no frames leaked, and a failure or ProcessExit ended the whole process with its code");
            KernelStop.Succeed();
        }

        // user-tasks (#231): the cases, with as many free frames after a second round as after the first; a process with room for three threads and one with none
        // but its own; one whose Main returns while the pool works; and what an async void method throws.
        public static void Tasks()
        {
            HalCpu.EnableInterrupts();
            ulong freeAfterFirst = 0;
            for (var round = 0; round < 2; round++)
            {
                RunOne("tasks", 0, 0, 0);
                if (round == 0)
                    freeAfterFirst = Mm.PhysicalMemory.FreeFrames;
                else if (Mm.PhysicalMemory.FreeFrames != freeAfterFirst)
                    KernelStop.Fail("user-tasks: frames leaked");
            }

            RunOne("tasks-few", 0, 3, 0);
            RunOne("tasks-few", 0, 1, 0);
            var left = Start("tasks-left", 0, 0, 0);
            if (left.End != ProcessEnd.Exited || left.Code != 42)
                KernelStop.Fail("user-tasks: a process whose Main had returned did not end with Main's code");
            var thrown = Start("tasks-async-void", 0, 0, 0);
            if (thrown.End != ProcessEnd.Exited || thrown.Code != 255)
                KernelStop.Fail("user-tasks: what an async void method threw did not end its process with 255");
            KernelLog.WriteLine("user-tasks: no frames leaked, and processes end as they should");
            KernelStop.Succeed();
        }

        // user-exceptions (#120): the cases, then what is caught when memory runs out, and what nobody catches.
        public static void Exceptions()
        {
            HalCpu.EnableInterrupts();
            RunOne("exceptions", 0, 0, 0);
            RunOne("exceptions-memory", 16UL * 1024 * 1024, 0, 0);
            ExpectUnhandled("exceptions-unhandled by-main", 0);
            ExpectUnhandled("exceptions-unhandled on-a-thread", 0);
            ExpectUnhandled("exceptions-unhandled without-message", 0);
            ExpectUnhandled("exceptions-unhandled out-of-memory", 16UL * 1024 * 1024);
            KernelLog.WriteLine("user-exceptions: each that nobody caught ended its process with 255");
            KernelStop.Succeed();
        }

        private static void ExpectUnhandled(string test, ulong memory)
        {
            var exit = Start(test, memory, 0, 0);
            if (exit.End != ProcessEnd.Exited || exit.Code != 255)
                KernelStop.Fail("user-exceptions: one that nobody caught did not end its process with 255");
        }

        // user-app (#47): the in-tree sample app, built as safe C# and signed, runs with three arguments and ends cleanly.
        public static void App()
        {
            HalCpu.EnableInterrupts();
            const string arguments = "pear apple fig";
            var bytes = stackalloc byte[arguments.Length];
            for (var i = 0; i < arguments.Length; i++)
                bytes[i] = (byte)arguments[i];
            if (!UserProgram.Run("hello-app", bytes, arguments.Length, out var exit, out var error))
            {
                KernelLog.Write("hello-app: could not load: ");
                KernelLog.WriteLine(ElfLoadErrors.Describe(error));
                KernelStop.Fail("user-app failed");
            }

            if (exit.End != ProcessEnd.Exited || exit.Code != 0)
                KernelStop.Fail("user-app: hello-app did not end cleanly");
            KernelLog.WriteLine("user-app: hello-app ran and ended cleanly");
            KernelStop.Succeed();
        }

        /// <summary>Runs one test with QuotaPolicy's root quota, stopping the run as failed unless it exits with 0.</summary>
        public static void RunOne(string test) => RunOne(test, 0, 0, 0);

        private static void RunOne(string test, ulong memory, ulong threads, uint capabilities)
        {
            var exit = Start(test, memory, threads, capabilities);
            if (exit.End != ProcessEnd.Exited || exit.Code != 0)
            {
                KernelLog.Write("kernel-tests: ended with code ");
                KernelLog.WriteDecimal(exit.Code);
                KernelLog.WriteLine(exit.End == ProcessEnd.Faulted ? ", killed by a fault" : "");
                KernelStop.Fail("kernel-tests failed");
            }
        }

        private static ProcessExit Start(string test, ulong memory, ulong threads, uint capabilities)
        {
            var arguments = stackalloc byte[test.Length + 1];
            for (var i = 0; i < test.Length; i++)
                arguments[i] = (byte)test[i];
            if (!UserProgram.Run("kernel-tests", arguments, test.Length, memory, threads, capabilities, out var exit, out var error))
            {
                KernelLog.Write("kernel-tests: could not load: ");
                KernelLog.WriteLine(ElfLoadErrors.Describe(error));
                KernelStop.Fail("kernel-tests failed");
            }

            return exit;
        }
    }
}
