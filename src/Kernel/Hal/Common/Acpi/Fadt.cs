namespace DotKernel.Hal.Acpi
{
    // The Fixed ACPI Description Table, for the power-management timer only (ACPI spec, "Fixed ACPI
    // Description Table (FADT)" and "Power Management Timer").
    internal static unsafe class Fadt
    {
        public const uint Signature = 0x5043_4146;     // "FACP"

        private const int PmTimerBlockOffset = 76;
        private const int PmTimerLengthOffset = 91;
        private const int FlagsOffset = 112;
        private const int ExtendedPmTimerBlockOffset = 208;
        private const uint FlagTimerValueExtended = 1u << 8;      // TMR_VAL_EXT: the counter has 32 bits
        private const uint FlagHardwareReduced = 1u << 20;        // HW_REDUCED_ACPI: no fixed hardware
        private const byte PmTimerLength = 4;

        /// <summary>
        /// The PM timer, from X_PM_TMR_BLK when the FADT has it and it is set, else from PM_TMR_BLK.
        /// False on a hardware-reduced platform, or when the FADT describes no timer.
        /// </summary>
        public static bool TryReadPmTimer(byte* table, uint length, out PmTimerBlock block)
        {
            block = default;
            if (length < FlagsOffset + 4)
                return false;

            var flags = LittleEndian.ReadUInt32(table + FlagsOffset);
            if ((flags & FlagHardwareReduced) != 0)
                return false;

            var is32Bit = (flags & FlagTimerValueExtended) != 0;
            if (length >= ExtendedPmTimerBlockOffset + GenericAddress.Length)
            {
                var extended = new GenericAddress(table + ExtendedPmTimerBlockOffset);
                if (extended.Address != 0
                    && extended.Space is GenericAddress.SpaceSystemIo or GenericAddress.SpaceSystemMemory)
                {
                    block = new PmTimerBlock(extended.Space == GenericAddress.SpaceSystemIo, extended.Address, is32Bit);
                    return true;
                }
            }

            var port = LittleEndian.ReadUInt32(table + PmTimerBlockOffset);
            if (port == 0 || table[PmTimerLengthOffset] != PmTimerLength)
                return false;

            block = new PmTimerBlock(true, port, is32Bit);
            return true;
        }
    }
}
