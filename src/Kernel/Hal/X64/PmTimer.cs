using DotKernel.Hal.Acpi;

namespace DotKernel.Hal.X64
{
    // The ACPI power-management timer: a free-running 3.579545 MHz up-counter of 24 or 32 bits, in an I/O
    // port or memory, as the FADT says. QEMU's q35 has the 24-bit kind.
    internal static class PmTimer
    {
        /// <summary>Its first port when it is read through ports (#54: never carved for a driver), with <see cref="PortCount"/>; 0 otherwise.</summary>
        public static ulong PortFirst => s_block.IsPort ? s_block.Address : 0;

        public static ulong PortCount => s_block.IsPort ? 4UL : 0UL;

        private static PmTimerBlock s_block;
        private static ulong s_mmio;

        public static int Bits => s_block.Is32Bit ? 32 : 24;

        public static void Use(PmTimerBlock block, ulong mmio)
        {
            s_block = block;
            s_mmio = mmio;
        }

        public static ulong Read()
        {
            var value = s_block.IsPort ? Instructions.InDword((ushort)s_block.Address) : Instructions.MmioRead32(s_mmio);
            return s_block.Is32Bit ? value : value & 0xFF_FFFF;
        }
    }
}
