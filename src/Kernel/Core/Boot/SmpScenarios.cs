using System.Threading;
using DotKernel.Core.Debug;
using DotKernel.Core.Mm;
using DotKernel.Core.Smp;
using DotKernel.Core.Sync;
using DotKernel.Core.Threading;
using DotKernel.Core.Time;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Boot
{
    // Every CPU at work (#24), run with -smp 4 and -smp 8.
    // smp: lock stress (one plain counter, every thread incrementing it under one SpinLock), an IPI round
    //   trip to every other CPU, threads that between them ran on every CPU, and a TLB shootdown: a page
    //   mapped to frame A and read on every CPU, remapped to frame B, must read as B everywhere. Then many
    //   shootdowns at once, from threads with interrupts enabled and masked (#162).
    // smp-panic: another CPU panics (from an IPI); its report must end the boot, and the boot CPU must stop.
    internal static unsafe class SmpScenarios
    {
        private const int Increments = 100_000;
        private const int ThreadsPerCpu = 2;
        private const int StormThreadsPerCpu = 4;
        private const int StormShootdowns = 5_000;
        private const ulong TimeoutNanoseconds = 30_000_000_000;
        private const ulong TestPage = 0xFFFF_FFFF_3F00_0000;   // in the map-stress scratch range, unused here
        private const ulong FirstValue = 0xAAAA_0000_0000_0001;
        private const ulong SecondValue = 0xBBBB_0000_0000_0002;

        private static SpinLock s_lock;
        private static long s_counter;
        private static ulong s_ranOn;
        private static PerCpuValues s_seen;

        public static void Run()
        {
            if (Cpus.OnlineCount < 2)
                KernelStop.Fail("smp: only one CPU is online");

            Tick.Start();
            HalCpu.EnableInterrupts();
            LockStress();
            PingEveryCpu();
            Shootdown();
            ShootdownStorm();
            HalCpu.DisableInterrupts();
            Tick.Stop();
            KernelStop.Succeed();
        }

        // The panic is raised from an IPI on another CPU: with one ready queue and no affinity yet (#26),
        // nothing would make a thread leave the boot CPU.
        public static void PanicElsewhere()
        {
            var target = -1;
            for (var i = 0; i < Cpus.Count && target < 0; i++)
            {
                if (i != Cpus.BootIndex && Cpus.IsOnline(i))
                    target = i;
            }

            if (target < 0)
                KernelStop.Fail("smp-panic: only one CPU is online");

            HalCpu.EnableInterrupts();
            Cpus.PingHook = &PanicHere;
            Ipi.Send(target, IpiReason.Ping);
            WaitFor(Cpus.Pings + 1, "smp-panic: the other CPU did not panic");
            KernelStop.Fail("smp-panic: the other CPU did not panic");
        }

        [KernelAllocates]
        private static void LockStress()
        {
            var count = Cpus.OnlineCount * ThreadsPerCpu;
            var threads = new KernelThread[count];
            for (var i = 0; i < count; i++)
                threads[i] = Scheduler.Create("lock", &Increment, i);
            for (var i = 0; i < count; i++)
                Scheduler.Start(threads[i]);

            for (var i = 0; i < count; i++)
                Scheduler.Join(threads[i]);
            var ranOn = s_ranOn;

            Kernel.Free(threads);
            var expected = (long)count * Increments;
            KernelLog.Write("smp: ");
            KernelLog.WriteDecimal((ulong)count);
            KernelLog.Write(" threads, ");
            KernelLog.WriteDecimal((ulong)s_counter);
            KernelLog.Write(" of ");
            KernelLog.WriteDecimal((ulong)expected);
            KernelLog.WriteLine(" increments under one lock");
            if (s_counter != expected)
                KernelStop.Fail("smp: increments were lost under the lock");

            var all = Cpus.Count == 64 ? 0xFFFF_FFFF_FFFF_FFFF : (1UL << Cpus.Count) - 1;
            KernelLog.Write("smp: threads ran on CPUs ");
            KernelLog.WriteHex(ranOn, 1);
            KernelLog.Write(" of ");
            KernelLog.WriteHex(all, 1);
            KernelLog.WriteLine();
            if (ranOn != all)
                KernelStop.Fail("smp: a CPU ran none of the threads");
        }

        // Each thread adds the CPUs it ran on before it ends, since Join frees it.
        private static void Increment(nint index)
        {
            for (var i = 0; i < Increments; i++)
            {
                var state = SpinLock.Acquire(ref s_lock);
                s_counter++;
                SpinLock.Release(ref s_lock, state);
            }

            var ranOn = Scheduler.Current.CpusRunOn;
            var done = SpinLock.Acquire(ref s_lock);
            s_ranOn |= ranOn;
            SpinLock.Release(ref s_lock, done);
        }

        private static void PingEveryCpu()
        {
            var before = Cpus.Pings;
            var self = CurrentCpu();
            var sent = 0;
            for (var i = 0; i < Cpus.Count; i++)
            {
                if (i != self && Cpus.IsOnline(i))
                {
                    Ipi.Send(i, IpiReason.Ping);
                    sent++;
                }
            }

            WaitFor(before + sent, "smp: not every CPU answered its IPI");
            KernelLog.Write("smp: ");
            KernelLog.WriteDecimal((ulong)sent);
            KernelLog.WriteLine(" IPIs sent and answered");
        }

        // QEMU keeps a TLB per virtual CPU, so without the shootdown the others would go on reading frame A.
        private static void Shootdown()
        {
            var first = PhysicalMemory.Allocate();
            var second = PhysicalMemory.Allocate();
            *PhysicalMemory.Map(first) = FirstValue;
            *PhysicalMemory.Map(second) = SecondValue;
            var page = new VirtAddr(TestPage);
            if (KernelAddressSpace.Map(page, first, PageFlags.Read | PageFlags.Write) != MapResult.Mapped)
                KernelStop.Fail("smp: could not map the test page");

            ReadOnEveryCpu(FirstValue, "smp: a CPU did not read frame A through the test page");
            PhysAddr unmapped;
            KernelAddressSpace.Unmap(page, 1, &unmapped);
            if (KernelAddressSpace.Map(page, second, PageFlags.Read | PageFlags.Write) != MapResult.Mapped)
                KernelStop.Fail("smp: could not map the test page again");
            ReadOnEveryCpu(SecondValue, "smp: a CPU still read frame A after the shootdown");

            KernelAddressSpace.Unmap(page, 1, &unmapped);
            PhysicalMemory.Free(first);
            PhysicalMemory.Free(second);
            KernelLog.Write("smp: TLB shootdown reached every CPU (");
            KernelLog.WriteDecimal(TlbShootdown.Requests);
            KernelLog.WriteLine(" requests so far)");
        }

        // More threads than CPUs, so that they are preempted while they wait for each other. One that took a request and was preempted
        // before it served it stopped every CPU for good.
        [KernelAllocates]
        private static void ShootdownStorm()
        {
            var count = Cpus.OnlineCount * StormThreadsPerCpu;
            var threads = new KernelThread[count];
            for (var i = 0; i < count; i++)
                threads[i] = Scheduler.Create("shootdown", &ShootDown, i);
            for (var i = 0; i < count; i++)
                Scheduler.Start(threads[i]);
            for (var i = 0; i < count; i++)
                Scheduler.Join(threads[i]);
            Kernel.Free(threads);
            KernelLog.Write("smp: ");
            KernelLog.WriteDecimal((ulong)count);
            KernelLog.WriteLine(" threads were done with their shootdowns");
        }

        // Every other thread as a syscall does it, with interrupts masked.
        private static void ShootDown(nint index)
        {
            for (var i = 0; i < StormShootdowns; i++)
            {
                var state = index % 2 == 0 ? HalCpu.SaveAndDisableInterrupts() : default;
                TlbShootdown.Invalidate(TestPage, 1);
                if (index % 2 == 0)
                    HalCpu.RestoreInterrupts(state);
            }
        }

        private static void ReadOnEveryCpu(ulong expected, string failure)
        {
            for (var i = 0; i < Cpus.Count; i++)
                s_seen.Values[i] = 0;
            Cpus.PingHook = &ReadTestPage;
            var before = Cpus.Pings;
            var self = CurrentCpu();
            var sent = 0;
            for (var i = 0; i < Cpus.Count; i++)
            {
                if (i != self && Cpus.IsOnline(i))
                {
                    Ipi.Send(i, IpiReason.Ping);
                    sent++;
                }
            }

            WaitFor(before + sent, failure);
            Cpus.PingHook = null;
            var state = HalCpu.SaveAndDisableInterrupts();
            ReadTestPage();
            HalCpu.RestoreInterrupts(state);
            for (var i = 0; i < Cpus.Count; i++)
            {
                if (Cpus.IsOnline(i) && HalCpu.LoadAcquire(ref s_seen.Values[i]) != (long)expected)
                    KernelStop.Fail(failure);
            }
        }

        // In interrupt context on each CPU (and on this one with interrupts masked).
        private static void ReadTestPage() =>
            Volatile.Write(ref s_seen.Values[Cpus.CurrentIndex], (long)*(ulong*)TestPage);

        private static void PanicHere() => Panic.Now("smp-panic: panic on another CPU");

        private static int CurrentCpu()
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            var cpu = Cpus.CurrentIndex;
            HalCpu.RestoreInterrupts(state);
            return cpu;
        }

        private static void WaitFor(long pings, string failure)
        {
            var deadline = Clock.Nanoseconds + TimeoutNanoseconds;
            while (Cpus.Pings < pings)
            {
                if (Clock.Nanoseconds > deadline)
                    KernelStop.Fail(failure);
                HalCpu.SpinWaitHint();
            }
        }

        private struct PerCpuValues
        {
            public fixed long Values[IHalSmp.MaxCpus];
        }
    }
}
