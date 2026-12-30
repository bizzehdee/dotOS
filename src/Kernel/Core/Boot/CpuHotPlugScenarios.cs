using System.Threading;
using DotKernel.Core.Debug;
using DotKernel.Core.Mm;
using DotKernel.Core.Smp;
using DotKernel.Core.Threading;
using DotKernel.Core.Time;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Boot
{
    // CPUs that stop and start again under load (#101), run with -smp 4. Threads that compute, that sleep, that shoot down TLB entries and one that may
    // run on only one CPU go on meanwhile, and each looks whether the CPU it is on is there. Then all of them must end, and no frame may be missing.
    internal static unsafe class CpuHotPlugScenarios
    {
        private const int Changes = 100;
        private const int Busy = 6;
        private const int Sleepers = 6;
        private const int ShootingDown = 2;
        private const int Threads = Busy + Sleepers + ShootingDown + 1;
        private const long Nap = 1_000_000;
        private const long LatestNap = 2_000_000_000;               // an emulated CPU can stand still for long
        private const ulong TimeoutNanoseconds = 30_000_000_000;
        private const ulong TestPage = 0xFFFF_FFFF_3F00_0000;       // in the map-stress scratch range, unused here

        private static RoundCounts s_rounds;
        private static int s_isOver;
        private static long s_onStopped;
        private static long s_late;
        private static long s_strays;

        [KernelAllocates]
        public static void Run()
        {
            if (Cpus.OnlineCount < 3)
                KernelStop.Fail("cpu-hot-plug: fewer than three CPUs are online");
            HalCpu.EnableInterrupts();
            Refusals();
            // Whatever a first round allocates for good is there after it.
            Change(Other(0), Cpus.TakeOffline(Other(0)), CpuChange.Done);
            Change(Other(0), Cpus.BringBack(Other(0)), CpuChange.Done);

            Scheduler.Sleep(10 * Nap);
            var before = PhysicalMemory.FreeFrames;
            Rounds();
            Scheduler.Sleep(100 * Nap);
            var after = PhysicalMemory.FreeFrames;
            if (after != before)
            {
                KernelLog.Write("cpu-hot-plug: frames free before and after: ");
                KernelLog.WriteDecimal(before);
                KernelLog.Write(", ");
                KernelLog.WriteDecimal(after);
                KernelLog.WriteLine();
                KernelStop.Fail("cpu-hot-plug: frames are missing");
            }

            HalCpu.DisableInterrupts();
            KernelStop.Succeed();
        }

        private static void Refusals()
        {
            Change(Cpus.BootIndex, Cpus.TakeOffline(Cpus.BootIndex), CpuChange.NotPossible);
            Change(Cpus.Count, Cpus.TakeOffline(Cpus.Count), CpuChange.NoSuchCpu);
            Change(-1, Cpus.BringBack(-1), CpuChange.NoSuchCpu);
            Change(Other(0), Cpus.BringBack(Other(0)), CpuChange.AlreadySo);
            Change(Other(0), Cpus.TakeOffline(Other(0)), CpuChange.Done);
            Change(Other(0), Cpus.TakeOffline(Other(0)), CpuChange.AlreadySo);
            Change(Other(0), Cpus.BringBack(Other(0)), CpuChange.Done);
            KernelLog.Write("cpu-hot-plug: what cannot be is refused, as for CPU ");
            KernelLog.WriteDecimal((ulong)Cpus.BootIndex);
            KernelLog.WriteLine(", which booted");
        }

        [KernelAllocates]
        private static void Rounds()
        {
            var threads = new KernelThread[Threads];
            for (var i = 0; i < Threads; i++)
                threads[i] = Scheduler.Create("hot-plug", &Work, i);
            Scheduler.SetAffinity(threads[Threads - 1], 1UL << Other(0));
            for (var i = 0; i < Threads; i++)
                Scheduler.Start(threads[i]);

            for (var i = 0; i < Changes; i++)
            {
                // Every tenth time all that can go.
                var count = i % 10 == 9 ? Cpus.Count - 1 : 1;
                for (var k = 0; k < count; k++)
                    Change(Other(i + k), Cpus.TakeOffline(Other(i + k)), CpuChange.Done);
                if (Cpus.OnlineCount != Cpus.Count - count)
                    KernelStop.Fail("cpu-hot-plug: the wrong number of CPUs is online");
                EveryThreadGoesOn();
                for (var k = 0; k < count; k++)
                    Change(Other(i + k), Cpus.BringBack(Other(i + k)), CpuChange.Done);
            }

            EveryThreadGoesOn();
            Volatile.Write(ref s_isOver, 1);
            for (var i = 0; i < Threads; i++)
                Scheduler.Join(threads[i]);
            Kernel.Free(threads);

            KernelLog.Write("cpu-hot-plug: ");
            KernelLog.WriteDecimal(Changes);
            KernelLog.Write(" times off and on, threads seen on a stopped CPU: ");
            KernelLog.WriteDecimal((ulong)s_onStopped);
            KernelLog.Write(", late sleepers: ");
            KernelLog.WriteDecimal((ulong)s_late);
            KernelLog.WriteLine();
            if (s_onStopped != 0 || s_late != 0)
                KernelStop.Fail("cpu-hot-plug: a thread was where or when it should not be");
            KernelLog.Write("cpu-hot-plug: the thread of one CPU ran ");
            KernelLog.WriteDecimal((ulong)s_strays);
            KernelLog.WriteLine(" times on others while that was off");
            if (s_strays == 0)
                KernelStop.Fail("cpu-hot-plug: the thread of one CPU never ran on another");
        }

        // The CPUs that did not boot, one after the other.
        private static int Other(int number)
        {
            var index = number % (Cpus.Count - 1);
            return index >= Cpus.BootIndex ? index + 1 : index;
        }

        private static void EveryThreadGoesOn()
        {
            var deadline = Clock.Nanoseconds + TimeoutNanoseconds;
            for (var i = 0; i < Threads; i++)
            {
                var seen = HalCpu.LoadAcquire(ref s_rounds.Of[i]);
                while (HalCpu.LoadAcquire(ref s_rounds.Of[i]) == seen)
                {
                    if (Clock.Nanoseconds >= deadline)
                        KernelStop.Fail("cpu-hot-plug: a thread does not go on");
                    Scheduler.Sleep(Nap / 4);
                }
            }
        }

        private static void Work(nint index)
        {
            while (HalCpu.LoadAcquire(ref s_isOver) == 0)
            {
                if (index < Busy)
                {
                    for (var i = 0; i < 20_000; i++)
                        HalCpu.SpinWaitHint();
                }
                else if (index < Busy + Sleepers || index == Threads - 1)
                {
                    var until = (long)Clock.Nanoseconds + Nap;
                    Scheduler.SleepUntil(until);
                    if ((long)Clock.Nanoseconds - until > LatestNap)
                        Interlocked.Add(ref s_late, 1);
                }
                else
                {
                    TlbShootdown.Invalidate(TestPage, 1);
                    Scheduler.Yield();
                }

                var state = HalCpu.SaveAndDisableInterrupts();
                var cpu = Cpus.CurrentIndex;
                if (!Cpus.IsOnline(cpu))
                    Interlocked.Add(ref s_onStopped, 1);
                if (index == Threads - 1 && cpu != Other(0))
                    Interlocked.Add(ref s_strays, 1);
                HalCpu.RestoreInterrupts(state);
                Interlocked.Add(ref s_rounds.Of[index], 1);
            }
        }

        private static void Change(int cpu, CpuChange result, CpuChange expected)
        {
            if (result == expected)
                return;
            KernelLog.Write("cpu-hot-plug: CPU ");
            KernelLog.WriteDecimal((ulong)(uint)cpu);
            KernelLog.Write(" gave ");
            KernelLog.WriteDecimal((ulong)result);
            KernelLog.Write(", not ");
            KernelLog.WriteDecimal((ulong)expected);
            KernelLog.WriteLine();
            KernelStop.Fail("cpu-hot-plug: a CPU did not do as it should");
        }

        private struct RoundCounts
        {
            public fixed long Of[Threads];
        }
    }
}
