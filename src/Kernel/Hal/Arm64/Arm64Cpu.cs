using System;
using System.Threading;
using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.DeviceTree;
using DotKernel.Hal.Limine;
using DotOS.Abi;

namespace DotKernel.Hal.Arm64
{
    internal sealed unsafe class Arm64Cpu : IHalCpu
    {
        private const ulong SctlrWxn = 1UL << 19;

        // SCTLR_EL1.SPAN: when clear, every exception taken to EL1 sets PSTATE.PAN again (#29), so a trap from user
        // mode, or one taken while a checked copy had PAN off, starts with user memory out of the kernel's reach.
        private const ulong SctlrSetPrivilegedAccessNeverOff = 1UL << 23;

        // SCTLR_EL1.UCI and UCT: cache maintenance and CTR_EL0 at EL0. DZE: DC ZVA at EL0. UMA: DAIF at EL0. These
        // stay as Limine left them except UMA, which must be clear: user code must not mask interrupts.
        private const ulong SctlrUserMask = 1UL << 9;
        private const int ReportedFeatureCount = 12;
        private const int RndrRetries = 10;

        private static ulong s_midr;
        private static Arm64Feature s_present;
        private static Arm64Feature s_enabled;

        private Arm64Cpu()
        {
        }

        public static void Detect(Requests* requests)
        {
            s_midr = Instructions.ReadMidr();
            s_present = IdRegisters.ReadFeatures();
        }

        public static CpuIdentity Identity => new(ImplementerName((uint)(s_midr >> 24) & 0xFF), "MIDR", s_midr);

        public static string BaselineName => "ARMv8.0-A with FP and AdvSIMD";

        public static bool MeetsBaseline => (s_present & Arm64Feature.Baseline) == Arm64Feature.Baseline;

        public static void EnableFeatures()
        {
            // Hal/Arm64/Entry.S turned FP/SIMD on (CPACR_EL1.FPEN) before any C# ran.
            s_enabled |= s_present & (Arm64Feature.FloatingPoint | Arm64Feature.AdvancedSimd);

            if ((s_present & Arm64Feature.PrivilegedAccessNever) != 0)
            {
                Instructions.EnablePan();
                s_enabled |= Arm64Feature.PrivilegedAccessNever;
            }

            // On from StartSigningReturns, or on a CPU that starts later from its entry stub (#105).
            s_enabled |= s_present & Arm64Feature.PointerAuthentication;

            Instructions.WriteSctlr((Instructions.ReadSctlr() | SctlrWxn) & ~(SctlrSetPrivilegedAccessNeverOff | SctlrUserMask));
            Instructions.TlbInvalidateAll();
            s_enabled |= Arm64Feature.WriteImpliesExecuteNever;
        }

        public static int FeatureCount => ReportedFeatureCount;

        public static CpuFeature GetFeature(int index)
        {
            var feature = (Arm64Feature)(1UL << index);
            var state = (s_enabled & feature) != 0 ? FeatureState.Enabled
                : (s_present & feature) != 0 ? FeatureState.Present
                : FeatureState.Absent;
            return new CpuFeature(FeatureName(feature), state);
        }

        // RNDR (FEAT_RNG, ARMv8.5) sets Z when it could not deliver a value in reasonable time; that is
        // transient, so it is retried a bounded number of times.
        public static bool TryReadHardwareRandom(out ulong value, out string source)
        {
            ulong result = 0;
            if ((s_present & Arm64Feature.RandomNumber) != 0)
            {
                for (var i = 0; i < RndrRetries; i++)
                {
                    if (Instructions.ReadRndr(&result) != 0)
                    {
                        value = result;
                        source = "RNDR";
                        return true;
                    }
                }
            }

            value = 0;
            source = null;
            return false;
        }

        public static ulong ReadCycleCounter() => Instructions.ReadVirtualCounter();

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

        // Volatile.Read is `ldar`, a load-acquire here.
        public static int LoadAcquire(ref int location) => Volatile.Read(ref location);

        public static long LoadAcquire(ref long location) => Volatile.Read(ref location);

        public static void SpinWaitHint() => Instructions.SpinWaitHint();

        // ACPI: the PPTT leaf for this CPU's processor UID (Limine's processor_id) and its SRAT GICC affinity.
        // Device tree: cpu-map, numa-node-id and capacity-dmips-mhz. Neither: the MPIDR, whose Aff0 numbers
        // threads only when MT is set (QEMU's virt never sets it). ACPI hybrid capacities are in CPPC objects,
        // which need AML (M10).
        public static void DescribeThisCpu(PlatformAccess* platform, out CpuPlace place)
        {
            place = default;
            place.Capacity = CpuPlace.FullCapacity;
            var local = Instructions.ReadCpuLocal();
            var affinity = local->HardwareId;
            if (platform->HasAcpi)
            {
                var uid = Arm64Smp.ProcessorUid((int)local->Index);
                var described = platform->Acpi.TryFind(Pptt.Signature, out var table, out var length)
                    && Pptt.TryRead(table, length, out var pptt) && pptt.TryDescribe(uid, ref place);
                if (platform->Acpi.TryFind(Srat.Signature, out table, out length)
                    && Srat.TryRead(table, length, out var srat) && srat.TryFindUidNode(uid, out var node))
                    place.Node = node;
                if (described)
                    return;
            }
            else if (platform->HasDeviceTree && platform->DeviceTree.TryFindCpuNode(affinity, out var cpu)
                && CpuMap.TryDescribe(platform->DeviceTree, cpu, ref place))
            {
                return;
            }

            const ulong MpidrMultithreading = 1UL << 24;
            var threaded = (Instructions.ReadMpidr() & MpidrMultithreading) != 0;
            place.Thread = threaded ? (uint)(affinity & 0xFF) : 0;
            place.Core = (uint)(threaded ? affinity >> 8 : affinity);
            place.Cluster = (uint)(threaded ? affinity >> 16 : affinity >> 8);
            place.Package = (uint)(threaded ? affinity >> 32 : affinity >> 16);
            place.LastLevelCache = place.Package;
            place.Source = "MPIDR";
        }

        public static void SetCpuLocal(CpuLocal* local) => Instructions.SetCpuLocal(local);

        public static CpuLocal* CpuLocal => Instructions.ReadCpuLocal();

        public static void WaitForInterrupt() => Instructions.WaitForInterrupt();

        // It comes back when an interrupt is pending, or at once when the firmware refuses; the plain wait takes the interrupt then.
        public static void WaitForInterrupt(IdleState state)
        {
            Arm64Smp.SuspendHere(state.Argument);
            Instructions.WaitForInterrupt();
        }

        public static string PlainWaitName => "wfi";

        public static string DeepWaitName => "PSCI CPU_SUSPEND";

        public static int FindIdleStates(PlatformAccess* platform, bool isForced, Span<IdleState> states)
        {
            if (!Arm64Smp.TryUsePsci(platform))
                return 0;
            if (isForced)
            {
                states[0] = new IdleState(0, 0);
                return 1;
            }

            return !platform->HasAcpi && platform->HasDeviceTree && platform->DeviceTree.TryFindCpuNode(Instructions.ReadCpuLocal()->HardwareId, out var cpu)
                ? IdleStateReader.Read(platform->DeviceTree, cpu, IdleStateReader.PsciParameter, IdleStateReader.PsciLosesRegisters, states) : 0;
        }

        // Boards have it behind their firmware's own interface (SCMI, or a mailbox).
        public static void ApplyPowerProfile(PowerProfile profile)
        {
        }

        public static string SpeedControlName => "the firmware";

        public static void Halt() => Instructions.HaltForever();

        private static string ImplementerName(uint implementer) => implementer switch
        {
            0x41 => "Arm",
            0x51 => "Qualcomm",
            0x61 => "Apple",
            _ => "unknown vendor",
        };

        private static string FeatureName(Arm64Feature feature) => feature switch
        {
            Arm64Feature.FloatingPoint => "FP",
            Arm64Feature.AdvancedSimd => "AdvSIMD",
            Arm64Feature.Crc32 => "CRC32",
            Arm64Feature.Aes => "AES",
            Arm64Feature.Sha1 => "SHA1",
            Arm64Feature.Sha2 => "SHA2",
            Arm64Feature.LargeSystemExtensions => "LSE",
            Arm64Feature.RandomNumber => "RNDR",
            Arm64Feature.PointerAuthentication => "PAuth",
            Arm64Feature.BranchTargetIdentification => "BTI",
            Arm64Feature.PrivilegedAccessNever => "PAN",
            Arm64Feature.WriteImpliesExecuteNever => "WXN",
            _ => "?",
        };

        // ID_AA64PFR0_EL1.CSV3 (bits 63:60) and CSV2 (bits 59:56): non-zero means the CPU is not affected by Meltdown, or
        // by branch target injection across contexts, with no help from software (Arm ARM D24.2.71).
        public static bool HasIoPorts => false;

        public static ulong ReadDevice(ulong address, int bytes) => bytes switch
        {
            1 => Instructions.MmioRead8((nuint)address),
            2 => Instructions.MmioRead16((nuint)address),
            4 => Instructions.MmioRead32((nuint)address),
            _ => Instructions.MmioRead64((nuint)address),
        };

        public static void WriteDevice(ulong address, int bytes, ulong value)
        {
            switch (bytes)
            {
                case 1: Instructions.MmioWrite8((nuint)address, (byte)value); break;
                case 2: Instructions.MmioWrite16((nuint)address, (ushort)value); break;
                case 4: Instructions.MmioWrite32((nuint)address, (uint)value); break;
                default: Instructions.MmioWrite64((nuint)address, value); break;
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

        // The smallest data cache line in bytes: CTR_EL0.DminLine, log2 of 4-byte words.
        internal static ulong DataCacheLine => 4UL << (int)((Instructions.ReadCtr() >> 16) & 0xF);

        // DMA to devices that do not snoop (#54, the Raspberry Pis): clean each line before a device reads, clean and
        // invalidate after it wrote, by address through the direct map; then wait for completion.
        public static void SyncDma(ulong address, ulong bytes, ulong direction)
        {
            var line = DataCacheLine;
            var end = address + bytes;
            for (var at = address & ~(line - 1); at < end; at += line)
            {
                if (direction == 1)
                    Instructions.CleanDataCacheLine(at);
                else
                    Instructions.CleanInvalidateDataCacheLine(at);
            }

            Instructions.DataSynchronizationBarrierSystem();
        }

        // CpuLocal.Hal, read by TrapVectors.S: the firmware's call that clears what the branch predictors remember, 0 for none.
        private const int BranchCallSlot = 1;
        private const ulong CallIsHvc = 1UL << 32;

        public static SpeculationReport Speculation
        {
            get
            {
                // FEAT_CSV2 and FEAT_CSV3 (ID_AA64PFR0_EL1). Of Arm's own cores without CSV3, Cortex-A75 is the one that Meltdown affects
                // (Trusted Firmware-A's advisory TFV-6).
                var pfr0 = Instructions.ReadIdAa64Pfr0();
                var csv3 = (pfr0 >> 60) & 0xF;
                var csv2 = (pfr0 >> 56) & 0xF;
                var isCortexA75 = (Instructions.ReadMidr() & MidrModelMask) == MidrCortexA75;
                var meltdown = csv3 != 0 ? SpeculationStatus.NotAffected : isCortexA75 ? SpeculationStatus.Affected : SpeculationStatus.NotReported;
                var meltdownSource = csv3 != 0 ? "CSV3" : isCortexA75 ? "Cortex-A75" : "CSV3 clear";
                if (Instructions.ReadCpuLocal()->Hal[BranchCallSlot] != 0)
                    return new SpeculationReport(meltdown, meltdownSource, SpeculationStatus.Guarded, null, "firmware call on each entry", "firmware call");
                return new SpeculationReport(meltdown, meltdownSource,
                    csv2 != 0 ? SpeculationStatus.NotAffected : SpeculationStatus.NotReported, csv2 != 0 ? "CSV2" : "CSV2 clear, no firmware call for it");
            }
        }

        private const ulong MidrModelMask = 0xFF00_FFF0;        // implementer and part
        private const ulong MidrCortexA75 = 0x4100_D0A0;

        public static void GuardSpeculation(PlatformAccess* platform)
        {
            var function = Arm64Smp.FindBranchWorkaround(platform, out var isHvc);
            Instructions.ReadCpuLocal()->Hal[BranchCallSlot] = function == 0 || !isHvc ? function : function | CallIsHvc;
        }

        // Read by the trap exit (TrapVectors.S).
        private const int ProgramKeySlot = 2;

        public static void StartSigningReturns(ulong keyLow, ulong keyHigh, delegate*<Requests*, ImageLayout*, void> next, Requests* requests, ImageLayout* layout)
        {
            if ((s_present & Arm64Feature.PointerAuthentication) == 0)
                next(requests, layout);
            // The assembly takes a low half of 0 for none.
            Instructions.StartSigning(keyLow == 0 ? 1 : keyLow, keyHigh, next, requests, layout);
        }

        public static void SetProgramKey(ulong keyLow, ulong keyHigh)
        {
            var local = Instructions.ReadCpuLocal();
            local->Hal[ProgramKeySlot] = keyLow;
            local->Hal[ProgramKeySlot + 1] = keyHigh;
        }

        public static void SeparatePrograms()
        {
            var call = Instructions.ReadCpuLocal()->Hal[BranchCallSlot];
            if (call != 0)
                Instructions.ClearBranches(call);
        }
    }
}
