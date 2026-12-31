using System.Runtime.InteropServices;
using System.Threading;
using DotKernel.Core.Debug;
using DotKernel.Core.Interrupts;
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
        private const long ChangePoll = 200_000;
        private const ulong PageBytes = 4096;
        private const int MaxTrapStacks = 4;

        private static CpuTable s_table;
        private static int s_online = 1;
        private static long s_pings;
        private static bool s_ready;
        private static bool s_canRestart;
        private static int s_isChanging;
        private static TrapStackTable s_trapStacks;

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

            fixed (TrapStackTable* tops = &s_trapStacks)
            {
                // A CPU that comes back has them already.
                var trapStacks = &tops->Top[(int)local->Index * MaxTrapStacks];
                for (var i = 0; i < HalTrap.TrapStacksPerCpu && i < MaxTrapStacks; i++)
                {
                    if (trapStacks[i] == 0)
                        trapStacks[i] = KernelStacks.Allocate() + KernelStacks.StackBytes;
                }

                HalTrap.InitialiseCpu(local, trapStacks);
            }

            HalSyscall.InitialiseCpu();
            HalIrq.InitialiseCpu();
            TlbShootdown.ServeMissed();
            HalTimer.InitialiseCpu();
            Topology.DescribeThisCpu();
            HalCpu.GuardSpeculation(InterruptStartup.Platform);
            Power.CpuPower.ApplyHere();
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

        /// <summary>Once all have started: whether CPUs can stop and start again on this machine (#101).</summary>
        public static void PrepareRestarts()
        {
            // Waking from sleep (#109) goes the same way, with one CPU too.
            var isPrepared = HalSmp.TryPrepareRestarts(InterruptStartup.Platform, KernelAddressSpace.Root, PhysicalMemory.StartFrames);
            s_canRestart = Count > 1 && isPrepared;
        }

        /// <summary>
        /// Stops CPU <paramref name="index"/> (#101) and waits until it has. <see cref="CpuChange.NotPossible"/> for the CPU that booted, which takes every
        /// device's interrupts, and on a machine that could not start it again.
        /// </summary>
        public static CpuChange TakeOffline(int index)
        {
            if ((uint)index >= (uint)Count)
                return CpuChange.NoSuchCpu;
            if (!s_canRestart || index == BootIndex)
                return CpuChange.NotPossible;
            if (Interlocked.Exchange(ref s_isChanging, 1) != 0)
                return CpuChange.Busy;
            var result = CpuChange.AlreadySo;
            if (IsOnline(index))
            {
                Scheduler.RetireCpu(index);
                while (IsOnline(index) || !HalSmp.HasStopped(index))
                    Scheduler.Sleep(ChangePoll);
                result = CpuChange.Done;
            }

            Volatile.Write(ref s_isChanging, 0);
            return result;
        }

        /// <summary>Starts CPU <paramref name="index"/> again and waits until it takes work. <see cref="CpuChange.Failed"/> when it does not come.</summary>
        public static CpuChange BringBack(int index)
        {
            if ((uint)index >= (uint)Count)
                return CpuChange.NoSuchCpu;
            if (!s_canRestart)
                return IsOnline(index) ? CpuChange.AlreadySo : CpuChange.NotPossible;
            if (Interlocked.Exchange(ref s_isChanging, 1) != 0)
                return CpuChange.Busy;
            var result = IsOnline(index) ? CpuChange.AlreadySo : Restart(index);
            Volatile.Write(ref s_isChanging, 0);
            return result;
        }

        // The stack for emergencies is mapped and nobody's while the CPU is off.
        private static CpuChange Restart(int index)
        {
            if (!HalSmp.HasStopped(index))
                return CpuChange.Failed;        // it did not come the last time, and nobody knows where it is
            var local = Local(index);
            local->PendingIpis = 0;
            local->InterruptDepth = 0;
            local->HandlingTrap = 0;
            local->PreemptRequested = 0;
            Scheduler.PrepareCpu(index);
            if (!HalSmp.TryRestart(index, local, local->EmergencyStackTop))
                return CpuChange.Failed;
            var deadline = Clock.Nanoseconds + StartTimeoutNanoseconds;
            while (!IsOnline(index) || (Scheduler.WorkingCpus & (1UL << index)) == 0)
            {
                if (Clock.Nanoseconds >= deadline)
                    return CpuChange.Failed;
                Scheduler.Sleep(ChangePoll);
            }

            return CpuChange.Done;
        }

        /// <summary>By the idle thread of a CPU that has given all its work away, interrupts masked. Never returns.</summary>
        public static void LeaveHere()
        {
            var local = HalCpu.CpuLocal;
            HalTimer.Disarm();
            HalIrq.LeaveCpu();
            Interlocked.Add(ref s_online, -1);
            Volatile.Write(ref local->Online, 0);
            TlbShootdown.LeaveHere();
            HalSmp.StopHere();
        }

        private struct TrapStackTable
        {
            public fixed ulong Top[IHalSmp.MaxCpus * MaxTrapStacks];
        }

        private struct CpuTable
        {
            public fixed ulong Local[IHalSmp.MaxCpus];
        }
    }
}
