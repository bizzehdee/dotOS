namespace DotKernel.Hal.Acpi
{
    // The Serial Port Console Redirection table (Microsoft SPCR 1.10; layout as in ACPICA's actbl3.h):
    // the firmware's console UART, its registers and its interrupt.
    internal static unsafe class Spcr
    {
        public const uint Signature = 0x5243_5053;     // "SPCR"

        /// <summary>Interface type of an Arm PL011 UART (DBG2, Table 3).</summary>
        public const byte InterfacePl011 = 0x03;

        private const int InterfaceTypeOffset = 36;
        private const int BaseAddressOffset = 40;
        private const int InterruptTypeOffset = 52;
        private const int InterruptOffset = 54;
        private const byte InterruptTypeGic = 1 << 3;

        /// <summary>
        /// The UART: its interface type, its registers, and its GSI when the table routes its interrupt
        /// through an Arm GIC (<paramref name="gicInterrupt"/>).
        /// </summary>
        public static bool TryRead(byte* table, uint length, out byte interfaceType, out GenericAddress registers, out bool gicInterrupt, out uint gsi)
        {
            interfaceType = 0;
            registers = default;
            gicInterrupt = false;
            gsi = 0;
            if (length < InterruptOffset + 4)
                return false;

            interfaceType = table[InterfaceTypeOffset];
            registers = new GenericAddress(table + BaseAddressOffset);
            gicInterrupt = (table[InterruptTypeOffset] & InterruptTypeGic) != 0;
            gsi = LittleEndian.ReadUInt32(table + InterruptOffset);
            return true;
        }
    }
}
