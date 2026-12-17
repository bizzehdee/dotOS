namespace DotKernel.Hal.Arm64
{
    // GICv3's per-CPU parts (GIC architecture specification IHI 0069): the boot CPU's redistributor,
    // which holds its SGIs and PPIs, and the CPU interface, reached through ICC_* system registers.
    internal static class GicV3
    {
        public const ulong FrameStride = 0x20000;               // RD_base and SGI_base, 64 KiB each
        public const ulong FrameStrideWithVlpi = 0x40000;       // plus VLPI_base and a reserved frame

        private const ulong RegisterType = 0x0008;
        private const ulong RegisterWaker = 0x0014;
        private const ulong SgiBase = 0x10000;
        private const ulong RegisterGroup0 = SgiBase + 0x0080;
        private const ulong RegisterSetEnable0 = SgiBase + 0x0100;
        private const ulong RegisterClearEnable0 = SgiBase + 0x0180;
        private const ulong RegisterPriority0 = SgiBase + 0x0400;
        private const ulong RegisterConfiguration1 = SgiBase + 0x0C04;
        private const ulong TypeVirtualLpis = 1UL << 1;
        private const ulong TypeLast = 1UL << 4;
        private const uint WakerProcessorSleep = 1u << 1;
        private const uint WakerChildrenAsleep = 1u << 2;
        private const ulong PriorityMaskAll = 0xFF;

        private static ulong s_redistributor;

        /// <summary>
        /// Walks the redistributor frames in [<paramref name="region"/>, + <paramref name="length"/>) for
        /// the one whose GICR_TYPER affinity is <paramref name="affinity"/> (Aff3.Aff2.Aff1.Aff0, one byte
        /// each), stopping at the frame marked Last. Returns 0 when none matches.
        /// </summary>
        public static ulong FindRedistributor(ulong region, ulong length, uint affinity)
        {
            for (ulong offset = 0; offset + FrameStride <= length;)
            {
                var frame = region + offset;
                var type = Read64(frame + RegisterType);
                if ((uint)(type >> 32) == affinity)
                    return frame;
                if ((type & TypeLast) != 0)
                    return 0;
                offset += (type & TypeVirtualLpis) != 0 ? FrameStrideWithVlpi : FrameStride;
            }

            return 0;
        }

        /// <summary>Wakes the redistributor, masks its SGIs and PPIs in Group 1, and turns the CPU interface on.</summary>
        public static void InitialiseCpu(ulong redistributor)
        {
            s_redistributor = redistributor;
            Write(RegisterWaker, Read(RegisterWaker) & ~WakerProcessorSleep);
            while ((Read(RegisterWaker) & WakerChildrenAsleep) != 0)
            {
            }

            Write(RegisterClearEnable0, 0xFFFF_FFFF);
            Write(RegisterGroup0, 0xFFFF_FFFF);
            for (ulong intid = 0; intid < 32; intid += 4)
                Write(RegisterPriority0 + intid, 0x0101_0101u * GicDistributor.DefaultPriority);

            Instructions.GicEnableSystemRegisters();
            Instructions.GicWritePriorityMask(PriorityMaskAll);
            Instructions.GicWriteBinaryPoint1(0);
            Instructions.GicWriteGroup1Enable(1);
        }

        public static void EnablePpi(uint intid, bool edge)
        {
            var bit = 1u << (int)(2 * (intid % 16) + 1);
            var value = Read(RegisterConfiguration1);
            Write(RegisterConfiguration1, edge ? value | bit : value & ~bit);
            Write(RegisterSetEnable0, 1u << (int)intid);
        }

        public static void DisablePpi(uint intid) => Write(RegisterClearEnable0, 1u << (int)intid);

        public static uint Acknowledge() => (uint)(Instructions.GicReadAcknowledge1() & 0xFF_FFFF);

        public static void EndOfInterrupt(uint intid) => Instructions.GicWriteEndOfInterrupt1(intid);

        private static ulong Read64(ulong address) =>
            Instructions.MmioRead32((nuint)address) | ((ulong)Instructions.MmioRead32((nuint)(address + 4)) << 32);

        private static uint Read(ulong register) => Instructions.MmioRead32((nuint)(s_redistributor + register));

        private static void Write(ulong register, uint value) => Instructions.MmioWrite32((nuint)(s_redistributor + register), value);
    }
}
