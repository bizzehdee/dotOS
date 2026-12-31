using DotKernel.Core.Debug;
using DotKernel.Core.Mm;
using DotKernel.Core.Power;
using DotKernel.Core.Smp;
using DotKernel.Core.Threading;
using DotKernel.Core.Time;
using DotKernel.Hal.Contracts;
using DotOS.Abi;

namespace DotKernel.Core.Boot
{
    // CPUs that wait in a deeper state (#102), run with -smp 4. An emulator saves nothing by it, and so has it only here. Each wait has to end for a timer
    // and for a thread that another CPU made ready, and with the performance profile there is none.
    internal static unsafe class IdleStateScenarios
    {
        private const int Naps = 100;
        private const long Nap = 2_000_000;
        private const long LatestNap = 2_000_000_000;               // an emulated CPU can stand still for long

        private static int s_ran;

        [KernelAllocates]
        public static void Run()
        {
            HalCpu.EnableInterrupts();
            CpuPower.FindStates(isForced: true);
            if (CpuPower.StateCount == 0)
                KernelStop.Fail("idle-states: this machine has no way to wait deeper");

            var before = CpuPower.DeepSleeps;
            var late = 0UL;
            for (var i = 0; i < Naps; i++)
            {
                var start = (long)Clock.Nanoseconds;
                Scheduler.Sleep(Nap);
                var slept = (long)Clock.Nanoseconds - start;
                if (slept < Nap)
                    KernelStop.Fail("idle-states: a sleep ended early");
                if (slept > Nap + LatestNap)
                    late++;
            }

            for (var i = 0; i < Naps; i++)
            {
                var thread = Scheduler.Create("woken", &Count, 0);
                Scheduler.SetAffinity(thread, 1UL << (i % Cpus.Count));
                Scheduler.Start(thread);
                Scheduler.Join(thread);
            }

            KernelLog.Write("idle-states: late sleepers: ");
            KernelLog.WriteDecimal(late);
            KernelLog.Write(", threads that ran: ");
            KernelLog.WriteDecimal((ulong)s_ran);
            KernelLog.WriteLine(CpuPower.DeepSleeps - before >= Naps ? ", deep waits: enough" : ", deep waits: too few");

            CpuPower.Use(PowerProfile.Performance);
            Scheduler.Sleep(10 * Nap);
            before = CpuPower.DeepSleeps;
            Scheduler.Sleep(10 * Nap);
            KernelLog.WriteLine(CpuPower.DeepSleeps == before ? "idle-states: none for performance" : "idle-states: some for performance");
            HalCpu.DisableInterrupts();
            KernelStop.Succeed();
        }

        private static void Count(nint argument) => s_ran++;
    }
}
