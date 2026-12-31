using System.Threading;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Hal.Arm64
{
    // The CPUs Limine reports (#24). Its MP response and info blocks are in bootloader-reclaimable memory:
    // the hardware IDs are copied here, and the info blocks are only written (to start a CPU) before the
    // kernel reclaims that memory.
    internal sealed unsafe class Arm64Smp : IHalSmp
    {
        // limine_mp_response (aarch64: revision, flags, bsp_mpidr, cpu_count, cpus)
        private const int ResponseCount = 24;
        private const int ResponseCpus = 32;

        // limine_mp_info (aarch64: u32 processor_id, u32 reserved1, mpidr, reserved, goto_address, extra_argument)
        private const int InfoHardwareId = 8;
        private const int InfoGotoAddress = 24;
        private const int InfoExtraArgument = 32;

        private static CpuTable s_cpus;
        private static int s_count = 1;
        private static int s_reported = 1;
        private static int s_boot;

        private const ulong PsciCpuSuspend = 0xC400_0001;
        private const ulong PsciCpuOff = 0x8400_0002;
        private const ulong PsciCpuOn = 0xC400_0003;
        private const ulong PsciAffinityInfo = 0xC400_0004;
        private const ulong PsciIsOff = 1;
        private const ulong PsciVersion = 0x8400_0000;
        private const ulong PsciFeatures = 0x8400_000A;         // since PSCI 1.0
        private const ulong SmcccVersion = 0x8000_0000;         // Arm DEN0028F, 7.2
        private const ulong SmcccArchFeatures = 0x8000_0001;
        private const ulong SmcccWorkaround1 = 0x8000_8000;     // CVE-2017-5715, Spectre v2
        private const ulong SmcccWorkaround3 = 0x8000_3FFF;     // the same, and CVE-2022-23960
        private const int SmcccWithWorkarounds = 0x1_0001;      // version 1.1
        private const ulong RestartCodeBytes = 512;             // dk_cpu_restart is no longer (Entry.S)

        private static Arm64Platform.PsciConduit s_conduit;
        private static PhysAddr s_restartEntry;
        private static ulong s_identityRoot;
        private static ulong s_restartFrame;
        private static CpuRestart* s_restart;

        private Arm64Smp()
        {
        }

        public static int CpuCount => s_count;

        public static int ReportedCount => s_reported;

        public static int BootCpuIndex => s_boot;

        public static ulong LowFrames => 0;

        public static string IpiName => Arm64Irq.IpiName;

        public static void Initialise(Requests* requests)
        {
            var response = requests->Mp.Response;
            if (response == null)
            {
                s_cpus.HardwareId[0] = 0;   // one CPU: no IPI ever needs it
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
                s_cpus.ProcessorUid[i] = *(uint*)info;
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

        // PSCI (Arm DEN 0022) starts a CPU at a physical address with its MMU off, and hands it one value: here the physical address of the frame that says
        // how it goes on (dk_cpu_restart). A small table maps that code at its physical address, for the moment in which the MMU goes on.
        public static bool TryPrepareRestarts(PlatformAccess* platform, PhysAddr kernelRoot, ulong lowFrames)
        {
            if (!TryUsePsci(platform)
                || !Arm64Mmu.Translate(kernelRoot, new VirtAddr(Instructions.CpuRestartAddress()), out s_restartEntry, out _, out _)
                || !Arm64Mmu.TryCreateRoot(out var identity))
                return false;
            var page = new PhysAddr(s_restartEntry.Value & ~0xFFFUL);
            if (Arm64Mmu.Map(identity, new VirtAddr(page.Value), page, PageFlags.Read | PageFlags.Execute, PageSize.Size4K) != MapResult.Mapped)
                return false;
            s_identityRoot = identity.Value;
            s_restartFrame = platform->AllocateFrames(1, 1);
            s_restart = (CpuRestart*)(platform->DirectMapOffset + s_restartFrame);
            return s_restartFrame != 0;
        }

        public static bool TryRestart(int index, CpuLocal* local, ulong stackTop)
        {
            // As this CPU has them.
            var level = Instructions.ReadCurrentExceptionLevel();
            s_restart->ExceptionLevel = level;
            s_restart->Hcr = level == 2 ? Instructions.ReadHcrEl2() : 0;
            s_restart->Mair = Instructions.ReadMair();
            s_restart->Tcr = Instructions.ReadTcr();
            s_restart->Ttbr1 = Instructions.ReadTtbr1();
            s_restart->Sctlr = Instructions.ReadSctlr();
            s_restart->Ttbr0 = s_identityRoot;
            s_restart->StackTop = stackTop;
            s_restart->Continue = Instructions.CpuRestartedAddress();
            s_restart->Local = (ulong)local;
            // It reads both with its caches off.
            Arm64Cpu.SyncDma((ulong)s_restart, (ulong)sizeof(CpuRestart), 1);
            Arm64Cpu.SyncDma(Instructions.CpuRestartAddress(), RestartCodeBytes, 1);
            return Call(PsciCpuOn, s_cpus.HardwareId[index], s_restartEntry.Value, s_restartFrame) == 0;
        }

        public static bool TryUsePsci(PlatformAccess* platform)
        {
            s_conduit = Arm64Platform.FindPsci(platform);
            return s_conduit != Arm64Platform.PsciConduit.None;
        }

        /// <summary>
        /// The firmware's call that clears this CPU's branch predictors, if it says that this one needs it (Arm DEN0028F, 7.5 and 7.7:
        /// the answer is 0), or 0. The way to ask is in its appendix on discovery: PSCI says whether there is a version to ask for.
        /// </summary>
        public static ulong FindBranchWorkaround(PlatformAccess* platform, out bool isHvc)
        {
            isHvc = false;
            if (platform == null || !TryUsePsci(platform))
                return 0;
            isHvc = s_conduit == Arm64Platform.PsciConduit.Hvc;
            if ((int)Call(PsciVersion, 0, 0, 0) < 0x1_0000 || (int)Call(PsciFeatures, SmcccVersion, 0, 0) < 0
                || (int)Call(SmcccVersion, 0, 0, 0) < SmcccWithWorkarounds)
                return 0;
            return (int)Call(SmcccArchFeatures, SmcccWorkaround3, 0, 0) == 0 ? SmcccWorkaround3
                : (int)Call(SmcccArchFeatures, SmcccWorkaround1, 0, 0) == 0 ? SmcccWorkaround1
                : 0;
        }

        /// <summary>CPU_SUSPEND into a state that keeps the registers (#102): it returns when an interrupt is pending, masked or not.</summary>
        public static void SuspendHere(uint state) => Call(PsciCpuSuspend, state, 0, 0);

        public static void StopHere()
        {
            Call(PsciCpuOff, 0, 0, 0);
            Arm64Cpu.Halt();
        }

        public static bool HasStopped(int index) => Call(PsciAffinityInfo, s_cpus.HardwareId[index], 0, 0) == PsciIsOff;

        private static ulong Call(ulong function, ulong first, ulong second, ulong third) => s_conduit == Arm64Platform.PsciConduit.Hvc
            ? Instructions.PsciHvc(function, first, second, third)
            : Instructions.PsciSmc(function, first, second, third);

        // Read by dk_cpu_restart (Entry.S), in this order.
        internal struct CpuRestart
        {
            public ulong ExceptionLevel;
            public ulong Hcr;
            public ulong Mair;
            public ulong Tcr;
            public ulong Ttbr1;
            public ulong Sctlr;
            public ulong Ttbr0;
            public ulong StackTop;
            public ulong Continue;
            public ulong Local;
        }

        public static void SendIpi(int index) => Arm64Irq.SendIpi(index, s_cpus.HardwareId[index]);

        private struct CpuTable
        {
            public fixed ulong HardwareId[IHalSmp.MaxCpus];
            public fixed long Info[IHalSmp.MaxCpus];
            public fixed uint ProcessorUid[IHalSmp.MaxCpus];
        }
    }
}
