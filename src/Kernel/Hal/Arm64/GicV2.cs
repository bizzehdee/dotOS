namespace DotKernel.Hal.Arm64
{
    // GICv2's CPU interface (GIC architecture specification IHI 0048B), memory-mapped. Group 0 is
    // signalled as IRQ (FIQEn clear) and both groups are enabled, which works whether or not the GIC
    // has the Security Extensions.
    internal static class GicV2
    {
        public const ulong MmioBytes = 0x2000;

        private const ulong RegisterControl = 0x00;
        private const ulong RegisterPriorityMask = 0x04;
        private const ulong RegisterBinaryPoint = 0x08;
        private const ulong RegisterAcknowledge = 0x0C;
        private const ulong RegisterEndOfInterrupt = 0x10;
        private const uint ControlEnableBothGroups = 0b11;
        private const uint PriorityMaskAll = 0xFF;

        // The SGI every CPU receives as the IPI (#24); GICv2 SGIs stay in Group 0 like its SPIs.
        public const uint IpiSgi = 1;

        // Banked: every CPU reaches its own interface at the same address.
        private static ulong s_mmio;

        public static void InitialiseCpu(ulong mmio)
        {
            s_mmio = mmio;
            Write(RegisterPriorityMask, PriorityMaskAll);
            Write(RegisterBinaryPoint, 0);
            Write(RegisterControl, ControlEnableBothGroups);
        }

        /// <summary>This CPU goes off (#101): its interface signals nothing.</summary>
        public static void LeaveCpu() => Write(RegisterControl, 0);

        /// <summary>
        /// The whole IAR value: the INTID in bits 9:0, and for an SGI the sender's CPU number in bits 12:10,
        /// which the end of interrupt must echo.
        /// </summary>
        public static uint Acknowledge() => Read(RegisterAcknowledge) & 0x1FFF;

        public static void EndOfInterrupt(uint acknowledged) => Write(RegisterEndOfInterrupt, acknowledged);

        private static uint Read(ulong register) => Instructions.MmioRead32((nuint)(s_mmio + register));

        private static void Write(ulong register, uint value) => Instructions.MmioWrite32((nuint)(s_mmio + register), value);
    }
}
