namespace DotKernel.Hal.Acpi
{
    // The Generic Timer Description Table (ACPI spec, "GTDT"; layout as in ACPICA's actbl1.h): the
    // generic timer's interrupts. A GSIV is the GIC INTID itself. Timer flags: bit 0 set for
    // edge-triggered, bit 1 set for active low.
    internal static unsafe class Gtdt
    {
        public const uint Signature = 0x5444_5447;     // "GTDT"

        private const int VirtualEl1Offset = 64;
        private const int VirtualEl2Offset = 96;
        private const byte VirtualEl2Revision = 3;
        private const uint FlagEdge = 1;

        /// <summary>
        /// The virtual timer's interrupt: EL1's, or EL2's when <paramref name="el2"/> (a revision 3 table
        /// that names one). Level-triggered unless the flags say edge.
        /// </summary>
        public static bool TryReadVirtualTimer(byte* table, uint length, bool el2, out uint gsiv, out bool edge)
        {
            gsiv = 0;
            edge = false;
            var offset = el2 ? VirtualEl2Offset : VirtualEl1Offset;
            if (length < offset + 8 || (el2 && table[8] < VirtualEl2Revision))
                return false;

            gsiv = LittleEndian.ReadUInt32(table + offset);
            edge = (LittleEndian.ReadUInt32(table + offset + 4) & FlagEdge) != 0;
            return gsiv != 0;
        }
    }
}
