namespace DotKernel.Hal.Arm64
{
    // A GICv2m MSI frame (Arm Server Base System Architecture, appendix "GICv2m"): a device's write of an SPI's INTID to
    // the frame's MSI_SETSPI_NS register raises that SPI as an edge. The frame owns a run of SPIs, which the firmware
    // names (ACPI's MADT entry, or arm,msi-base-spi in the device tree) or MSI_TYPER gives. Each MSI is one of those
    // SPIs, routed to the boot CPU like every other.
    internal static unsafe class GicV2m
    {
        public const ulong MmioBytes = 0x1000;

        private const ulong RegisterType = 0x008;
        private const ulong RegisterSetSpi = 0x040;
        private const int MaxSpis = 1024;

        private static ulong s_frame;
        private static uint s_first;
        private static uint s_count;
        private static SpiBits s_taken;

        /// <summary>
        /// Takes the frame at <paramref name="physical"/>, mapped at <paramref name="mmio"/>. The SPIs are
        /// <paramref name="first"/> and the <paramref name="count"/> after it when <paramref name="spisGiven"/>, otherwise
        /// MSI_TYPER's. False when they are not SPIs this distributor has.
        /// </summary>
        public static bool TryInitialise(ulong physical, ulong mmio, bool spisGiven, uint first, uint count)
        {
            if (!spisGiven)
            {
                var type = Instructions.MmioRead32((nuint)(mmio + RegisterType));
                first = (type >> 16) & 0x3FF;
                count = type & 0x3FF;
            }

            if (count == 0 || count > MaxSpis || first < GicDistributor.FirstSpi || first + count > GicDistributor.InterruptLimit)
                return false;
            s_frame = physical;
            s_first = first;
            s_count = count;
            return true;
        }

        public static bool Available => s_count != 0;

        public static bool IsMsi(uint intid) => s_count != 0 && intid >= s_first && intid < s_first + s_count;

        /// <summary>A free SPI of the frame: the device writes <paramref name="intid"/> to <paramref name="address"/>.</summary>
        public static bool TryAllocate(out uint intid, out ulong address)
        {
            address = s_frame + RegisterSetSpi;
            for (var i = 0u; i < s_count; i++)
            {
                var bit = 1UL << (int)(i % 64);
                if ((s_taken.Bits[i / 64] & bit) != 0)
                    continue;
                s_taken.Bits[i / 64] |= bit;
                intid = s_first + i;
                return true;
            }

            intid = 0;
            return false;
        }

        public static void Free(uint intid)
        {
            if (!IsMsi(intid))
                return;
            var i = intid - s_first;
            s_taken.Bits[i / 64] &= ~(1UL << (int)(i % 64));
        }

        private struct SpiBits
        {
            public fixed ulong Bits[MaxSpis / 64];
        }
    }
}
