namespace DotKernel.Hal.X64
{
    // Reads the vendor, the signature and the features the kernel cares about from CPUID.
    internal static unsafe class CpuidFeatures
    {
        private const uint LeafVendor = 0x0;
        private const uint LeafFeatures = 0x1;
        private const uint LeafStructuredFeatures = 0x7;
        private const uint LeafExtendedMax = 0x8000_0000;
        private const uint LeafExtendedFeatures = 0x8000_0001;

        // "AuthenticAMD" and "GenuineIntel" as CPUID leaf 0 returns them in ebx, edx, ecx.
        private const uint AmdEbx = 0x6874_7541, AmdEdx = 0x6974_6E65, AmdEcx = 0x444D_4163;
        private const uint IntelEbx = 0x756E_6547, IntelEdx = 0x4965_6E69, IntelEcx = 0x6C65_746E;

        public static CpuVendor ReadVendor(out uint maxLeaf)
        {
            CpuidResult r;
            Instructions.Cpuid(LeafVendor, 0, &r);
            maxLeaf = r.Eax;
            if (r.Ebx == AmdEbx && r.Edx == AmdEdx && r.Ecx == AmdEcx)
                return CpuVendor.Amd;
            if (r.Ebx == IntelEbx && r.Edx == IntelEdx && r.Ecx == IntelEcx)
                return CpuVendor.Intel;
            return CpuVendor.Unknown;
        }

        // The CPUID leaf 1 eax value: stepping, model, family and their extended fields.
        public static uint ReadSignature()
        {
            CpuidResult r;
            Instructions.Cpuid(LeafFeatures, 0, &r);
            return r.Eax;
        }

        public static X64Feature ReadFeatures(uint maxLeaf)
        {
            CpuidResult r;
            var features = X64Feature.None;

            Instructions.Cpuid(LeafFeatures, 0, &r);
            features |= Bit(r.Ecx, 0, X64Feature.Sse3);
            features |= Bit(r.Ecx, 9, X64Feature.Ssse3);
            features |= Bit(r.Ecx, 13, X64Feature.Cmpxchg16b);
            features |= Bit(r.Ecx, 17, X64Feature.Pcid);
            features |= Bit(r.Edx, 13, X64Feature.GlobalPages);
            features |= Bit(r.Ecx, 19, X64Feature.Sse41);
            features |= Bit(r.Ecx, 20, X64Feature.Sse42);
            features |= Bit(r.Ecx, 23, X64Feature.Popcnt);
            features |= Bit(r.Ecx, 26, X64Feature.Xsave);
            features |= Bit(r.Ecx, 28, X64Feature.Avx);
            features |= Bit(r.Ecx, 30, X64Feature.Rdrand);

            if (maxLeaf >= LeafStructuredFeatures)
            {
                Instructions.Cpuid(LeafStructuredFeatures, 0, &r);
                features |= Bit(r.Ebx, 5, X64Feature.Avx2);
                features |= Bit(r.Ebx, 7, X64Feature.Smep);
                features |= Bit(r.Ebx, 10, X64Feature.Invpcid);
                features |= Bit(r.Ebx, 18, X64Feature.Rdseed);
                features |= Bit(r.Ebx, 20, X64Feature.Smap);
            }

            Instructions.Cpuid(LeafExtendedMax, 0, &r);
            if (r.Eax >= LeafExtendedFeatures)
            {
                Instructions.Cpuid(LeafExtendedFeatures, 0, &r);
                features |= Bit(r.Ecx, 0, X64Feature.LahfSahf);
                features |= Bit(r.Edx, 20, X64Feature.NoExecute);
            }

            // Write protection is architectural on every x86-64 CPU; only whether CR0.WP is set varies.
            return features | X64Feature.WriteProtect;
        }

        private static X64Feature Bit(uint register, int bit, X64Feature feature) =>
            (register & (1u << bit)) != 0 ? feature : X64Feature.None;
    }
}
