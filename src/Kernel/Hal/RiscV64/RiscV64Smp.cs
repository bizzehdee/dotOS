using System.Threading;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Hal.RiscV64
{
    // The CPUs Limine reports (#24). Its MP response and info blocks are in bootloader-reclaimable memory:
    // the hardware IDs are copied here, and the info blocks are only written (to start a CPU) before the
    // kernel reclaims that memory.
    internal sealed unsafe class RiscV64Smp : IHalSmp
    {
        // limine_mp_response (riscv64: revision, flags, bsp_hartid, cpu_count, cpus)
        private const int ResponseCount = 24;
        private const int ResponseCpus = 32;

        // limine_mp_info (riscv64: processor_id, hartid, reserved, goto_address, extra_argument)
        private const int InfoHardwareId = 8;
        private const int InfoGotoAddress = 24;
        private const int InfoExtraArgument = 32;

        private static CpuTable s_cpus;
        private static int s_count = 1;
        private static int s_reported = 1;
        private static int s_boot;
        private static PhysAddr s_restartEntry;
        private static ulong s_restartFrame;
        private static HartRestart* s_restart;

        private RiscV64Smp()
        {
        }

        public static int CpuCount => s_count;

        public static int ReportedCount => s_reported;

        public static int BootCpuIndex => s_boot;

        public static ulong LowFrames => 0;

        public static string IpiName => RiscV64Irq.IpiName;

        public static void Initialise(Requests* requests)
        {
            var response = requests->Mp.Response;
            if (response == null)
            {
                s_cpus.HardwareId[0] = RiscV64Cpu.BootHartId;
                return;
            }

            var bootId = *(ulong*)(response + 16);
            var reported = *(ulong*)(response + ResponseCount);
            var infos = *(byte***)(response + ResponseCpus);
            s_reported = (int)reported;
            s_count = reported > IHalSmp.MaxCpus ? IHalSmp.MaxCpus : (int)reported;
            for (var i = 0; i < s_count; i++)
            {
                var info = infos[i];
                s_cpus.Info[i] = (long)info;
                s_cpus.ProcessorUid[i] = (uint)*(ulong*)info;
                s_cpus.HardwareId[i] = *(ulong*)(info + InfoHardwareId);
                if (s_cpus.HardwareId[i] == bootId)
                    s_boot = i;
            }
        }

        public static ulong HardwareId(int index) => s_cpus.HardwareId[index];

        /// <summary>CPU <paramref name="index"/>'s ACPI processor UID (0 without ACPI), from Limine's processor_id.</summary>
        public static uint ProcessorUid(int index) => s_cpus.ProcessorUid[index];

        // The protocol: write extra_argument first, then publish goto_address with a release store or
        // stronger; the parked CPU reads it with acquire semantics and jumps.
        public static void Start(int index, CpuLocal* local)
        {
            var info = (byte*)s_cpus.Info[index];
            *(ulong*)(info + InfoExtraArgument) = (ulong)local;
            Interlocked.Exchange(ref *(long*)(info + InfoGotoAddress), (long)Instructions.ApEntryAddress());
        }

        // SBI's hart state management (v3.0, "Hart State Management Extension") starts a hart at a physical address with paging off, and hands it one value:
        // here the physical address of the frame that says how it goes on (dk_hart_restart).
        public static bool TryPrepareRestarts(PlatformAccess* platform, PhysAddr kernelRoot, ulong lowFrames)
        {
            if (!Sbi.ProbeExtension(Sbi.ExtensionHartState)
                || !RiscV64Mmu.Translate(kernelRoot, new VirtAddr(Instructions.HartRestartAddress()), out s_restartEntry, out _, out _))
                return false;
            s_restartFrame = platform->AllocateFrames(1, 1);
            s_restart = (HartRestart*)(platform->DirectMapOffset + s_restartFrame);
            return s_restartFrame != 0;
        }

        public static bool TryRestart(int index, CpuLocal* local, ulong stackTop)
        {
            s_restart->Satp = RiscV64Mmu.KernelSatp;
            s_restart->StackTop = stackTop;
            s_restart->Continue = Instructions.HartRestartedAddress();
            s_restart->Local = (ulong)local;
            Interlocked.MemoryBarrier();
            return Sbi.StartHart(s_cpus.HardwareId[index], s_restartEntry.Value, s_restartFrame);
        }

        public static void StopHere()
        {
            Sbi.StopHart();
            RiscV64Cpu.Halt();
        }

        public static bool HasStopped(int index) => Sbi.IsHartStopped(s_cpus.HardwareId[index]);

        // Read by dk_hart_restart (Entry.S), in this order.
        private struct HartRestart
        {
            public ulong Satp;
            public ulong StackTop;
            public ulong Continue;
            public ulong Local;
        }

        public static void SendIpi(int index) => RiscV64Irq.SendIpi(index, s_cpus.HardwareId[index]);

        private struct CpuTable
        {
            public fixed ulong HardwareId[IHalSmp.MaxCpus];
            public fixed long Info[IHalSmp.MaxCpus];
            public fixed uint ProcessorUid[IHalSmp.MaxCpus];
        }
    }
}
