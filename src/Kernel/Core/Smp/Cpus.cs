using System.Runtime.InteropServices;
using System.Threading;
using DotKernel.Core.Debug;
using DotKernel.Core.Mm;
using DotKernel.Core.Threading;
using DotKernel.Core.Time;
using DotKernel.Hal;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Core.Smp
{
    /// <summary>
    /// Every CPU Limine reports (#24). Each gets a <see cref="CpuLocal"/> block, an emergency stack and an
    /// idle thread; the others are started once interrupts work on the boot CPU, and the boot CPU waits until
    /// each runs on the kernel's own page tables and stack before Limine's memory, where they were parked,
    /// is reclaimed.
    /// </summary>
    internal static unsafe class Cpus
    {
        private const ulong StartTimeoutNanoseconds = 5_000_000_000;
        private const ulong PageBytes = 4096;

        private static CpuTable s_table;
        private static int s_online = 1;
        private static long s_pings;
        private static bool s_ready;

        public static int Count => HalSmp.CpuCount;

        public static int OnlineCount => HalCpu.LoadAcquire(ref s_online);

        public static int BootIndex => HalSmp.BootCpuIndex;

        /// <summary>IPIs counted by the Ping reason, for the smp scenario.</summary>
        public static long Pings => HalCpu.LoadAcquire(ref s_pings);

        public static CpuLocal* Local(int index) => (CpuLocal*)s_table.Local[index];

        /// <summary>Whether per-CPU data exists yet.</summary>
        public static bool Ready => s_ready;

        /// <summary>This CPU's index; stable only while the caller cannot move (interrupts masked).</summary>
        public static int CurrentIndex => (int)HalCpu.CpuLocal->Index;

        /// <summary>
        /// After the heap and kernel stacks: every CPU's block, and the boot CPU's per-CPU pointer, so per-CPU
        /// state exists before interrupts and threads.
        /// </summary>
        public static void Initialise(Requests* requests, ImageLayout* layout)
        {
            HalSmp.Initialise(requests);
            for (var i = 0; i < Count; i++)
            {
                var local = (CpuLocal*)PhysicalMemory.Map(PhysicalMemory.Allocate());
                local->Self = local;
                local->Index = (ulong)i;
                local->HardwareId = HalSmp.HardwareId(i);
                local->EmergencyStackTop = i == BootIndex
                    ? layout->EmergencyStackTop
                    : KernelStacks.Allocate() + KernelStacks.StackBytes;
                s_table.Local[i] = (ulong)local;
            }

            var boot = Local(BootIndex);
            boot->Online = 1;
            boot->TablesActive = 1;
            HalCpu.SetCpuLocal(boot);
            s_ready = true;
            KernelLog.StartBuffering();
        }

        /// <summary>Prints "smp: n CPUs reported, IPIs through x" once interrupts are up.</summary>
        public static void WriteReport()
        {
            KernelLog.Write("smp: ");
            KernelLog.WriteDecimal((ulong)HalSmp.ReportedCount);
            KernelLog.Write(HalSmp.ReportedCount == 1 ? " CPU reported" : " CPUs reported");
            if (HalSmp.ReportedCount > Count)
            {
                KernelLog.Write(", the first ");
                KernelLog.WriteDecimal((ulong)Count);
                KernelLog.Write(" used");
            }

            KernelLog.Write(", IPIs through ");
            KernelLog.WriteLine(HalSmp.IpiName);
        }

        /// <summary>
        /// Starts every other CPU and waits up to 5 s for each to come online. A CPU that does not is
        /// reported and left out; nothing is sent to it.
        /// </summary>
        public static void StartOthers()
        {
            for (var i = 0; i < Count; i++)
            {
                if (i != BootIndex)
                    HalSmp.Start(i, Local(i));
            }

            var deadline = Clock.Nanoseconds + StartTimeoutNanoseconds;
            while (OnlineCount < Count && Clock.Nanoseconds < deadline)
                HalCpu.SpinWaitHint();

            for (var i = 0; i < Count; i++)
            {
                if (HalCpu.LoadAcquire(ref Local(i)->Online) == 0)
                {
                    KernelLog.Write("smp: CPU ");
                    KernelLog.WriteDecimal((ulong)i);
                    KernelLog.WriteLine(" did not start");
                }
            }

            KernelLog.Write("smp: ");
            KernelLog.WriteDecimal((ulong)OnlineCount);
            KernelLog.WriteLine(OnlineCount == 1 ? " CPU online" : " CPUs online");
        }

        /// <summary>Whether CPU <paramref name="index"/> runs on the kernel's tables, so it can take an IPI and hold TLB entries.</summary>
        public static bool IsOnline(int index) => HalCpu.LoadAcquire(ref Local(index)->Online) != 0;

        /// <summary>For the smp scenario: run on each CPU that takes a Ping IPI, in interrupt context.</summary>
        public static delegate*<void> PingHook { get; set; }

        public static void CountPing()
        {
            var hook = PingHook;
            if (hook != null)
                hook();
            Interlocked.Add(ref s_pings, 1);
        }

        /// <summary>From the Stop IPI: another CPU panicked.</summary>
        public static void StopHere() => HalCpu.Halt();

        /// <summary>Sends every other online CPU the Stop IPI; for a panic.</summary>
        public static void StopOthers()
        {
            if (!s_ready)
                return;
            var self = CurrentIndex;
            for (var i = 0; i < Count; i++)
            {
                if (i != self && IsOnline(i))
                    Ipi.Send(i, IpiReason.Stop);
            }
        }

        // Each other CPU arrives here from its Hal/<Arch>/Entry.S stub, on Limine's stack and page tables,
        // with FP/SIMD on and interrupts masked. Limine's tables map the kernel image and the direct map, which
        // is all this touches until the kernel's own tables are active.
        [UnmanagedCallersOnly(EntryPoint = "dk_ap_main")]
        private static void StartHere(CpuLocal* local)
        {
            HalCpu.EnableFeatures();
            HalMmu.InitialiseCpu();
            HalMmu.Activate(KernelAddressSpace.Root);
            HalCpu.SetCpuLocal(local);
            Volatile.Write(ref local->TablesActive, 1);

            var trapStacks = stackalloc ulong[4];
            for (var i = 0; i < HalTrap.TrapStacksPerCpu && i < 4; i++)
                trapStacks[i] = KernelStacks.Allocate() + KernelStacks.StackBytes;
            HalTrap.InitialiseCpu(local, trapStacks);
            HalSyscall.InitialiseCpu();
            HalIrq.InitialiseCpu();
            HalTimer.InitialiseCpu();
            Topology.DescribeThisCpu();
            Scheduler.EnterIdle();
        }

        /// <summary>The first thing each CPU's idle thread does: count itself online.</summary>
        public static void MarkOnline()
        {
            var local = HalCpu.CpuLocal;
            if (local->Online != 0)
                return;
            Volatile.Write(ref local->Online, 1);
            Interlocked.Add(ref s_online, 1);
        }

        private struct CpuTable
        {
            public fixed ulong Local[IHalSmp.MaxCpus];
        }
    }
}
