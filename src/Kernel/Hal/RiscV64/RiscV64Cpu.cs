using System;
using System.Threading;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.DeviceTree;
using DotKernel.Hal.Limine;
using DotOS.Abi;

namespace DotKernel.Hal.RiscV64
{
    internal sealed unsafe class RiscV64Cpu : IHalCpu
    {
        private const ulong SstatusSum = 1UL << 18;
        private const ulong SstatusFsMask = 3UL << 13;
        private const int ReportedFeatureCount = 12;

        // Device trees are a few KiB; this only bounds what a corrupt header could make the reader touch.
        private const ulong MaxDeviceTreeSize = 1024 * 1024;
        private const int SeedPolls = 1000;
        private const ulong SeedEs16 = 2;
        private const ulong SeedDead = 3;

        private static ulong s_vendorId;
        private static ulong s_architectureId;
        private static bool s_isaKnown;
        private static RiscVExtension s_present;
        private static bool s_floatingPointEnabled;
        private static bool s_supervisorUserAccessOff;

        private RiscV64Cpu()
        {
        }

        // S-mode cannot read misa or the machine ID registers: the IDs come from SBI, and the ISA from
        // the boot hart's node in the device tree.
        public static void Detect(Requests* requests)
        {
            s_vendorId = Sbi.MachineVendorId();
            s_architectureId = Sbi.MachineArchitectureId();

            var dtb = requests->Dtb.Response;
            var hart = requests->RiscVBspHartId.Response;
            var hartId = hart != null ? hart->HartId : 0;
            BootHartId = hartId;
            if (dtb == null || !FlattenedDeviceTree.TryOpen(dtb->Blob, MaxDeviceTreeSize, out var tree)
                || !tree.TryFindCpuNode(hartId, out var node))
                return;

            if (tree.TryGetProperty(node, "riscv,isa-extensions", out var list, out var listLength))
                s_isaKnown = RiscVIsa.TryParseExtensionList(list, listLength, out s_present);
            else if (tree.TryGetProperty(node, "riscv,isa", out var isa, out var isaLength))
                s_isaKnown = RiscVIsa.TryParseIsaString(isa, isaLength, out s_present);
        }

        /// <summary>The boot hart's ID, kept from Limine's answer: interrupt controllers name harts by it.</summary>
        public static ulong BootHartId { get; private set; }

        public static CpuIdentity Identity => new(VendorName(s_vendorId), "marchid", s_architectureId);

        public static string BaselineName => "RV64GC";

        // Without a device tree the ISA is unknown, and the kernel does not assume it.
        public static bool MeetsBaseline => s_isaKnown && (s_present & RiscVExtension.Baseline) == RiscVExtension.Baseline;

        public static void EnableFeatures()
        {
            // Hal/RiscV64/Entry.S set sstatus.FS before any C# ran.
            s_floatingPointEnabled = (s_present & (RiscVExtension.F | RiscVExtension.D)) == (RiscVExtension.F | RiscVExtension.D)
                && (Instructions.SstatusRead() & SstatusFsMask) != 0;

            // SUM clear: an S-mode access to a user page faults (plan M1), like PAN on arm64 and SMAP on x64.
            Instructions.SstatusClear(SstatusSum);
            s_supervisorUserAccessOff = (Instructions.SstatusRead() & SstatusSum) == 0;
        }

        public static int FeatureCount => ReportedFeatureCount;

        // Whether the device tree reported every extension in `extensions`, for other parts of the HAL.
        public static bool Has(RiscVExtension extensions) => (s_present & extensions) == extensions;

        public static CpuFeature GetFeature(int index) => index switch
        {
            0 => new CpuFeature("FP", s_floatingPointEnabled ? FeatureState.Enabled : Presence(RiscVExtension.F | RiscVExtension.D)),
            1 => new CpuFeature("C", Presence(RiscVExtension.C)),
            2 => new CpuFeature("V", Presence(RiscVExtension.V)),
            3 => new CpuFeature("Zba", Presence(RiscVExtension.Zba)),
            4 => new CpuFeature("Zbb", Presence(RiscVExtension.Zbb)),
            5 => new CpuFeature("Zbs", Presence(RiscVExtension.Zbs)),
            6 => new CpuFeature("Zicond", Presence(RiscVExtension.Zicond)),
            7 => new CpuFeature("Zicbom", Presence(RiscVExtension.Zicbom)),
            8 => new CpuFeature("Zkr", Presence(RiscVExtension.Zkr)),
            9 => new CpuFeature("Sstc", Presence(RiscVExtension.Sstc)),
            10 => new CpuFeature("Svpbmt", Presence(RiscVExtension.Svpbmt)),
            11 => new CpuFeature("SUM off", s_supervisorUserAccessOff ? FeatureState.Enabled : FeatureState.Absent),
            _ => new CpuFeature("?", FeatureState.Absent),
        };

        // The Zkr seed CSR gives 16 bits of entropy per read when its status (OPST, bits 31:30) is ES16;
        // BIST and WAIT mean try again, DEAD that the source has failed (RISC-V scalar cryptography 1.0.1,
        // section 4.1). Four ES16 reads make 64 bits, within a bounded number of polls.
        public static bool TryReadHardwareRandom(out ulong value, out string source)
        {
            value = 0;
            source = null;
            if ((s_present & RiscVExtension.Zkr) == 0)
                return false;

            ulong result = 0;
            var collected = 0;
            for (var poll = 0; poll < SeedPolls && collected < 4; poll++)
            {
                var seed = Instructions.ReadSeed();
                var status = (seed >> 30) & 3;
                if (status == SeedDead)
                    return false;
                if (status != SeedEs16)
                    continue;
                result = (result << 16) | (seed & 0xFFFF);
                collected++;
            }

            if (collected < 4)
                return false;
            value = result;
            source = "Zkr seed";
            return true;
        }

        public static ulong ReadCycleCounter() => Instructions.ReadTime();

        public static void RaiseInvalidInstruction() => Instructions.InvalidInstruction();

        public static void EnableInterrupts() => Instructions.EnableInterrupts();

        public static void DisableInterrupts() => Instructions.DisableInterrupts();

        public static InterruptState SaveAndDisableInterrupts() => new(Instructions.SaveAndDisableInterrupts() != 0);

        public static void RestoreInterrupts(InterruptState state)
        {
            if (state.WereEnabled)
                Instructions.EnableInterrupts();
        }

        public static bool InterruptsEnabled => Instructions.InterruptsEnabled() != 0;

        // .NET 11's riscv64 JIT compiles Volatile.Read to `fence rw,rw; lw`: the fence orders earlier accesses
        // before the load, but nothing keeps later ones after it. The barrier after the load does
        // (.learnings/riscv64-jit-volatile-read-is-not-acquire.md).
        public static int LoadAcquire(ref int location)
        {
            var value = Volatile.Read(ref location);
            Interlocked.MemoryBarrier();
            return value;
        }

        public static long LoadAcquire(ref long location)
        {
            var value = Volatile.Read(ref location);
            Interlocked.MemoryBarrier();
            return value;
        }

        public static void SpinWaitHint() => Instructions.SpinWaitHint();

        // The device tree's cpu-map, numa-node-id and capacity-dmips-mhz; without a cpu-map each hart is its own
        // core in one package. (QEMU's virt ignores -smp threads and makes its NUMA nodes the clusters.)
        public static void DescribeThisCpu(PlatformAccess* platform, out CpuPlace place)
        {
            place = default;
            place.Capacity = CpuPlace.FullCapacity;
            var hart = Instructions.ReadCpuLocal()->HardwareId;
            if (platform->HasDeviceTree && platform->DeviceTree.TryFindCpuNode(hart, out var cpu)
                && CpuMap.TryDescribe(platform->DeviceTree, cpu, ref place))
                return;

            place.Core = (uint)hart;
            place.Source = "hart ID";
        }

        public static void SetCpuLocal(CpuLocal* local) => Instructions.SetCpuLocal(local);

        public static CpuLocal* CpuLocal => Instructions.ReadCpuLocal();

        public static void WaitForInterrupt() => Instructions.WaitForInterrupt();

        // It comes back when an interrupt is pending, or at once when the firmware refuses; the plain wait takes the interrupt then.
        public static void WaitForInterrupt(IdleState state)
        {
            Sbi.SuspendHart(state.Argument);
            Instructions.WaitForInterrupt();
        }

        public static string PlainWaitName => "wfi";

        public static string DeepWaitName => "SBI hart suspend";

        public static int FindIdleStates(PlatformAccess* platform, bool isForced, Span<IdleState> states)
        {
            if (!Sbi.ProbeExtension(Sbi.ExtensionHartState))
                return 0;
            if (isForced)
            {
                states[0] = new IdleState(Sbi.DefaultRetentiveSuspend, 0);
                return 1;
            }

            return platform->HasDeviceTree && platform->DeviceTree.TryFindCpuNode(Instructions.ReadCpuLocal()->HardwareId, out var cpu)
                ? IdleStateReader.Read(platform->DeviceTree, cpu, IdleStateReader.SbiParameter, IdleStateReader.SbiLosesRegisters, states) : 0;
        }

        // SBI's CPPC extension is not used yet.
        public static void ApplyPowerProfile(PowerProfile profile)
        {
        }

        public static string SpeedControlName => "the firmware";

        public static void Halt() => Instructions.HaltForever();

        private static FeatureState Presence(RiscVExtension extensions) =>
            (s_present & extensions) == extensions ? FeatureState.Present : FeatureState.Absent;

        // mvendorid holds a JEDEC manufacturer ID; 0 means the implementation does not give one (QEMU).
        private static string VendorName(ulong vendorId) => vendorId switch
        {
            0 => "unspecified vendor",
            0x489 => "SiFive",
            0x5B7 => "T-Head",
            0x31E => "Andes",
            _ => "unknown vendor",
        };

        // RISC-V defines no architectural way for a hart to report speculative-execution weaknesses.
        public static bool HasIoPorts => false;

        public static ulong ReadDevice(ulong address, int bytes) => bytes switch
        {
            1 => Instructions.MmioRead8(address),
            2 => Instructions.MmioRead16(address),
            4 => Instructions.MmioRead32(address),
            _ => Instructions.MmioRead64(address),
        };

        public static void WriteDevice(ulong address, int bytes, ulong value)
        {
            switch (bytes)
            {
                case 1: Instructions.MmioWrite8(address, (byte)value); break;
                case 2: Instructions.MmioWrite16(address, (ushort)value); break;
                case 4: Instructions.MmioWrite32(address, (uint)value); break;
                default: Instructions.MmioWrite64(address, value); break;
            }
        }

        public static uint ReadPort(ushort port, int bytes) => 0;

        public static void WritePort(ushort port, int bytes, uint value)
        {
        }

        public static bool TryGetKernelPorts(int index, out ulong first, out ulong count)
        {
            first = 0;
            count = 0;
            return false;
        }

        public static void SetIoPermissions(byte* bitmap, ulong key)
        {
        }

        // QEMU's virt DMA is coherent; a fence orders the stores. Zicbom cache operations come with real boards.
        public static void SyncDma(ulong address, ulong bytes, ulong direction) => System.Threading.Interlocked.MemoryBarrier();

        public static SpeculationReport Speculation =>
            new(SpeculationStatus.NotReported, "no architectural reporting", SpeculationStatus.NotReported, "no architectural reporting");

        // The architecture has no control over what the predictors remember.
        public static void GuardSpeculation(PlatformAccess* platform)
        {
        }

        // Return addresses are not signed here: the next function at once.
        public static void StartSigningReturns(ulong keyLow, ulong keyHigh, delegate*<Requests*, ImageLayout*, void> next, Requests* requests, ImageLayout* layout) =>
            next(requests, layout);

        public static void SetProgramKey(ulong keyLow, ulong keyHigh)
        {
        }

        public static void SeparatePrograms()
        {
        }
    }
}
