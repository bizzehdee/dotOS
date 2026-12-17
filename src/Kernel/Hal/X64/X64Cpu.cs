using System.Threading;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Hal.X64
{
    internal sealed unsafe class X64Cpu : IHalCpu
    {
        private const ulong Cr0WriteProtect = 1UL << 16;
        private const ulong Cr4OsXsave = 1UL << 18;
        private const ulong Cr4Smep = 1UL << 20;
        private const ulong Cr4Smap = 1UL << 21;
        private const uint MsrEfer = 0xC000_0080;
        private const ulong EferNoExecuteEnable = 1UL << 11;
        private const uint Xcr0 = 0;
        private const ulong Xcr0X87 = 1UL << 0;
        private const ulong Xcr0Sse = 1UL << 1;
        private const ulong Xcr0Avx = 1UL << 2;
        private const uint CpuidLeafXsave = 0xD;

        // The features in the order the boot report lists them.
        private const int ReportedFeatureCount = 16;

        private const int RdseedRetries = 100;
        private const int RdrandRetries = 10;

        private static CpuVendor s_vendor;
        private static uint s_signature;
        private static X64Feature s_present;
        private static X64Feature s_enabled;

        private X64Cpu()
        {
        }

        public static void Detect(Requests* requests)
        {
            s_vendor = CpuidFeatures.ReadVendor(out var maxLeaf);
            s_signature = CpuidFeatures.ReadSignature();
            s_present = CpuidFeatures.ReadFeatures(maxLeaf);
        }

        public static CpuIdentity Identity => new(VendorName(s_vendor), "CPUID signature", s_signature);

        public static string BaselineName => "x86-64-v2";

        public static bool MeetsBaseline => (s_present & X64Feature.X86_64V2) == X64Feature.X86_64V2;

        public static void EnableFeatures()
        {
            if (Has(X64Feature.Xsave))
            {
                Instructions.WriteCr4(Instructions.ReadCr4() | Cr4OsXsave);
                var xcr0 = Xcr0X87 | Xcr0Sse;
                if (Has(X64Feature.Avx))
                    xcr0 |= Xcr0Avx;
                Instructions.WriteExtendedControlRegister(Xcr0, xcr0);
                CpuidResult sizes;
                Instructions.Cpuid(CpuidLeafXsave, 0, &sizes);
                Instructions.UseXsaveForTraps(sizes.Ebx);   // EBX: the area size for the current XCR0
                s_enabled |= X64Feature.Xsave;
                if ((xcr0 & Xcr0Avx) != 0)
                    s_enabled |= X64Feature.Avx;
            }

            if (Has(X64Feature.NoExecute))
            {
                var efer = Instructions.ReadMsr(MsrEfer);
                if ((efer & EferNoExecuteEnable) == 0)
                    Instructions.WriteMsr(MsrEfer, efer | EferNoExecuteEnable);
                s_enabled |= X64Feature.NoExecute;
            }

            var cr0 = Instructions.ReadCr0();
            if ((cr0 & Cr0WriteProtect) == 0)
                Instructions.WriteCr0(cr0 | Cr0WriteProtect);
            s_enabled |= X64Feature.WriteProtect;

            var cr4 = Instructions.ReadCr4();
            if (Has(X64Feature.Smep))
            {
                cr4 |= Cr4Smep;
                s_enabled |= X64Feature.Smep;
            }

            if (Has(X64Feature.Smap))
            {
                cr4 |= Cr4Smap;
                s_enabled |= X64Feature.Smap;
            }

            Instructions.WriteCr4(cr4);
        }

        public static int FeatureCount => ReportedFeatureCount;

        public static CpuFeature GetFeature(int index)
        {
            var feature = (X64Feature)(1UL << index);
            var state = (s_enabled & feature) != 0 ? FeatureState.Enabled
                : (s_present & feature) != 0 ? FeatureState.Present
                : FeatureState.Absent;
            return new CpuFeature(FeatureName(feature), state);
        }

        // RDSEED gives conditioned entropy straight from the source; RDRAND a DRBG output reseeded from it.
        // Either can report a transient failure (CF clear), so each is retried a bounded number of times,
        // as Intel's guidance suggests (DRNG Software Implementation Guide, 5.2 and 5.3).
        public static bool TryReadHardwareRandom(out ulong value, out string source)
        {
            ulong result = 0;
            if (Has(X64Feature.Rdseed))
            {
                for (var i = 0; i < RdseedRetries; i++)
                {
                    if (Instructions.ReadRdseed(&result) != 0)
                    {
                        value = result;
                        source = "RDSEED";
                        return true;
                    }
                }
            }

            if (Has(X64Feature.Rdrand))
            {
                for (var i = 0; i < RdrandRetries; i++)
                {
                    if (Instructions.ReadRdrand(&result) != 0)
                    {
                        value = result;
                        source = "RDRAND";
                        return true;
                    }
                }
            }

            value = 0;
            source = null;
            return false;
        }

        public static ulong ReadCycleCounter() => Instructions.ReadTimeStampCounter();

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

        // Volatile.Read is a plain load under x86's ordering here.
        public static int LoadAcquire(ref int location) => Volatile.Read(ref location);

        public static long LoadAcquire(ref long location) => Volatile.Read(ref location);

        public static void SpinWaitHint() => Instructions.SpinWaitHint();

        public static void SetCpuLocal(CpuLocal* local) => Instructions.SetCpuLocal(local);

        public static CpuLocal* CpuLocal => Instructions.ReadCpuLocal();

        public static void WaitForInterrupt() => Instructions.WaitForInterrupt();

        public static void Halt() => Instructions.HaltForever();

        private static bool Has(X64Feature feature) => (s_present & feature) != 0;

        private static string VendorName(CpuVendor vendor) => vendor switch
        {
            CpuVendor.Amd => "AMD",
            CpuVendor.Intel => "Intel",
            _ => "unknown vendor",
        };

        private static string FeatureName(X64Feature feature) => feature switch
        {
            X64Feature.Sse3 => "SSE3",
            X64Feature.Ssse3 => "SSSE3",
            X64Feature.Sse41 => "SSE4.1",
            X64Feature.Sse42 => "SSE4.2",
            X64Feature.Popcnt => "POPCNT",
            X64Feature.Cmpxchg16b => "CMPXCHG16B",
            X64Feature.LahfSahf => "LAHF-SAHF",
            X64Feature.Xsave => "XSAVE",
            X64Feature.Avx => "AVX",
            X64Feature.Avx2 => "AVX2",
            X64Feature.NoExecute => "NX",
            X64Feature.WriteProtect => "WP",
            X64Feature.Smep => "SMEP",
            X64Feature.Smap => "SMAP",
            X64Feature.Rdrand => "RDRAND",
            X64Feature.Rdseed => "RDSEED",
            _ => "?",
        };
    }
}
