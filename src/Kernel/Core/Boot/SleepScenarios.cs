using System.Threading;
using DotKernel.Core.Debug;
using DotKernel.Core.Power;
using DotKernel.Core.Smp;
using DotKernel.Core.Threading;
using DotKernel.Core.Time;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Boot
{
    // The machine sleeps and is woken ten times (#109), run with -smp 4 and QEMU's S3 on; the test wakes it. A thread that sleeps meanwhile and
    // one on each CPU show that timers and IPIs work afterwards, and the clock may neither go back nor jump.
    internal static unsafe class SleepScenarios
    {
        private const int Rounds = 10;
        private const long Nap = 5_000_000;
        private const byte SaveToMemory = 1;                        // what q35's \_S3 gives for both registers
        private const ulong MostClockStep = 1_000_000_000;

        private static int s_isOver;
        private static int s_naps;
        private static int s_ran;

        [KernelAllocates]
        public static void Run()
        {
            HalCpu.EnableInterrupts();
            var sleeper = Scheduler.Create("sleeper", &Nod, 0);
            Scheduler.Start(sleeper);
            if (Cpus.Count > 1 && MachineSleep.Enter(SaveToMemory, SaveToMemory) != SleepResult.NotPossible)
                KernelStop.Fail("sleep: not refused while other CPUs are online");
            for (var round = 0; round < Rounds; round++)
            {
                for (var i = 0; i < Cpus.Count; i++)
                {
                    if (i != Cpus.BootIndex && Cpus.TakeOffline(i) != CpuChange.Done)
                        KernelStop.Fail("sleep: a CPU did not stop");
                }

                KernelLog.WriteLine("sleep: going to sleep");
                var before = Clock.Nanoseconds;
                var result = MachineSleep.Enter(SaveToMemory, SaveToMemory);
                var after = Clock.Nanoseconds;
                if (result != SleepResult.Woken)
                    KernelStop.Fail(result == SleepResult.NotPossible ? "sleep: not possible here" : "sleep: the machine stayed awake");
                if (after < before || after - before > MostClockStep)
                    KernelStop.Fail("sleep: the clock went back or jumped");

                for (var i = 0; i < Cpus.Count; i++)
                {
                    if (i != Cpus.BootIndex && Cpus.BringBack(i) != CpuChange.Done)
                        KernelStop.Fail("sleep: a CPU did not come back");
                    var thread = Scheduler.Create("woken", &Count, 0);
                    Scheduler.SetAffinity(thread, 1UL << i);
                    Scheduler.Start(thread);
                    Scheduler.Join(thread);
                }

                var naps = HalCpu.LoadAcquire(ref s_naps);
                Scheduler.Sleep(4 * Nap);
                while (HalCpu.LoadAcquire(ref s_naps) == naps)
                    Scheduler.Sleep(Nap);
                KernelLog.WriteLine("sleep: awake");
            }

            Volatile.Write(ref s_isOver, 1);
            Scheduler.Join(sleeper);
            KernelLog.Write("sleep: threads that ran after it: ");
            KernelLog.WriteDecimal((ulong)s_ran);
            KernelLog.WriteLine();
            HalCpu.DisableInterrupts();
            KernelStop.Succeed();
        }

        private static void Nod(nint argument)
        {
            while (HalCpu.LoadAcquire(ref s_isOver) == 0)
            {
                Scheduler.Sleep(Nap);
                Interlocked.Add(ref s_naps, 1);
            }
        }

        private static void Count(nint argument) => Interlocked.Add(ref s_ran, 1);
    }
}
