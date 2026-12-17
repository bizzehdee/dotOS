using System.Threading;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Hal.Arm64
{
    internal sealed unsafe class Arm64Cpu : IHalCpu
    {
        private const ulong SctlrWxn = 1UL << 19;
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

            Instructions.WriteSctlr(Instructions.ReadSctlr() | SctlrWxn);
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

        public static void SetCpuLocal(CpuLocal* local) => Instructions.SetCpuLocal(local);

        public static CpuLocal* CpuLocal => Instructions.ReadCpuLocal();

        public static void WaitForInterrupt() => Instructions.WaitForInterrupt();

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
    }
}
