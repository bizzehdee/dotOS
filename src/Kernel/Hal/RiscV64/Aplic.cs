namespace DotKernel.Hal.RiscV64
{
    // An APLIC interrupt domain (AIA 1.0, "Advanced Platform-Level Interrupt Controller"): the
    // supervisor domain firmware delegated the sources to. In direct mode it delivers to a hart's IDC;
    // in MSI mode it sends each source as identity = source number to the hart's IMSIC, through the
    // MSI addresses firmware configured in the root domain.
    internal static unsafe class Aplic
    {
        private const ulong DomainConfiguration = 0x0000;
        private const ulong SourceConfiguration = 0x0004;      // sourcecfg[i] at + 4 (i - 1)
        private const ulong SetPendingNumber = 0x1CDC;
        private const ulong ClearEnable = 0x1F00;
        private const ulong SetEnableNumber = 0x1EDC;
        private const ulong ClearEnableNumber = 0x1FDC;
        private const ulong Target = 0x3004;                   // target[i] at + 4 (i - 1)
        private const ulong InterruptDeliveryControl = 0x4000;
        private const ulong IdcStride = 32;
        private const ulong IdcDelivery = 0x00;
        private const ulong IdcForce = 0x04;
        private const ulong IdcThreshold = 0x08;
        private const ulong IdcClaim = 0x1C;
        private const uint DomainEnable = 1u << 8;
        private const uint DomainMsiDelivery = 1u << 2;
        private const int TargetHartShift = 18;
        private const uint SourceEdgeRising = 4;
        private const uint SourceEdgeFalling = 5;
        private const uint SourceLevelHigh = 6;
        private const uint SourceLevelLow = 7;
        private const int MaxSources = 1023;

        private static ulong s_mmio;
        private static ulong s_idc;
        private static uint s_hartIndex;
        private static LevelSources s_level;

        public static bool MsiDelivery { get; private set; }

        public static uint Sources { get; private set; }

        public static void Initialise(ulong mmio, uint sources, bool msiDelivery, uint hartIndex)
        {
            s_mmio = mmio;
            Sources = sources > MaxSources ? MaxSources : sources;
            MsiDelivery = msiDelivery;
            s_hartIndex = hartIndex;
            Write(DomainConfiguration, 0);
            for (uint word = 0; word <= Sources / 32; word++)
                Write(ClearEnable + 4 * word, 0xFFFF_FFFF);
            if (!msiDelivery)
            {
                s_idc = mmio + InterruptDeliveryControl + IdcStride * hartIndex;
                Instructions.MmioWrite32(s_idc + IdcForce, 0);
                Instructions.MmioWrite32(s_idc + IdcThreshold, 0);       // nothing blocked
                Instructions.MmioWrite32(s_idc + IdcDelivery, 1);
            }

            Write(DomainConfiguration, DomainEnable | (msiDelivery ? DomainMsiDelivery : 0));
        }

        public static void Enable(uint source, bool level, bool activeLow)
        {
            var mode = level ? (activeLow ? SourceLevelLow : SourceLevelHigh) : (activeLow ? SourceEdgeFalling : SourceEdgeRising);
            Write(SourceConfiguration + 4 * (source - 1), mode);

            // Direct: hart index and priority 1. MSI: hart index, guest 0, and the source number as the
            // identity the IMSIC sees.
            Write(Target + 4 * (source - 1), (s_hartIndex << TargetHartShift) | (MsiDelivery ? source : 1));
            if (level)
                s_level.Bits[source / 32] |= 1u << (int)(source % 32);
            else
                s_level.Bits[source / 32] &= ~(1u << (int)(source % 32));
            Write(SetEnableNumber, source);
        }

        public static void Disable(uint source) => Write(ClearEnableNumber, source);

        /// <summary>Direct mode: the highest-priority pending source, now claimed; 0 when none.</summary>
        public static uint ClaimDirect() => Instructions.MmioRead32(s_idc + IdcClaim) >> 16;

        // In MSI mode the APLIC clears a level source's pending bit when it sends the MSI and then ignores
        // the wire until it drops; setipnum re-pends the source only if the wire is still asserted.
        public static void Complete(uint source)
        {
            if (MsiDelivery && source <= Sources && (s_level.Bits[source / 32] & (1u << (int)(source % 32))) != 0)
                Write(SetPendingNumber, source);
        }

        private static void Write(ulong register, uint value) => Instructions.MmioWrite32(s_mmio + register, value);

        private unsafe struct LevelSources
        {
            public fixed uint Bits[(MaxSources + 1) / 32];
        }
    }
}
