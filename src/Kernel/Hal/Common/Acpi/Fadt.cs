namespace DotKernel.Hal.Acpi
{
    // The Fixed ACPI Description Table, for the power-management timer, the reset register and the ARM boot flags (ACPI
    // spec, "Fixed ACPI Description Table (FADT)", "Power Management Timer" and "Reset Register").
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
        private const int ResetRegisterOffset = 116;
        private const int ResetValueOffset = 128;
        private const int ArmBootFlagsOffset = 129;
        private const uint FlagResetRegisterSupported = 1u << 10;   // RESET_REG_SUP

        /// <summary>ARM_BOOT_ARCH bit 0: PSCI is implemented.</summary>
        public const ushort ArmPsciCompliant = 1;

        /// <summary>ARM_BOOT_ARCH bit 1: PSCI is called with HVC rather than SMC.</summary>
        public const ushort ArmPsciUseHvc = 2;

        private const int EventAOffset = 56;
        private const int EventBOffset = 60;
        private const int EventLengthOffset = 88;
        private const int ExtendedEventAOffset = 148;
        private const int ExtendedEventBOffset = 160;
        private const int ControlAOffset = 64;
        private const int ControlBOffset = 68;
        private const int ControlLengthOffset = 89;
        private const int ExtendedControlAOffset = 172;
        private const int ExtendedControlBOffset = 184;
        private const int FirmwareControlOffset = 36;
        private const int EventInterruptOffset = 46;
        private const int ExtendedFirmwareControlOffset = 132;

        /// <summary>SCI_INT (#66), the interrupt the platform's events raise; false on a hardware-reduced platform, which has none.</summary>
        public static bool TryReadEventInterrupt(byte* table, uint length, out uint interrupt)
        {
            interrupt = 0;
            if (length < FlagsOffset + 4 || (LittleEndian.ReadUInt32(table + FlagsOffset) & FlagHardwareReduced) != 0)
                return false;
            interrupt = (uint)(table[EventInterruptOffset] | table[EventInterruptOffset + 1] << 8);
            return interrupt != 0;
        }

        /// <summary>The FACS's physical address (#66), from X_FIRMWARE_CTRL when it is set; 0 without one.</summary>
        public static ulong ReadFacs(byte* table, uint length)
        {
            ulong address = 0;
            if (length >= ExtendedFirmwareControlOffset + 8)
                address = LittleEndian.ReadUInt32(table + ExtendedFirmwareControlOffset) | (ulong)LittleEndian.ReadUInt32(table + ExtendedFirmwareControlOffset + 4) << 32;
            return address != 0 || length < FirmwareControlOffset + 4 ? address : LittleEndian.ReadUInt32(table + FirmwareControlOffset);
        }

        /// <summary>The reset register and the value that resets the machine (#58), when the FADT says it has one.</summary>
        public static bool TryReadReset(byte* table, uint length, out GenericAddress register, out byte value)
        {
            register = default;
            value = 0;
            if (length < ResetValueOffset + 1 || (LittleEndian.ReadUInt32(table + FlagsOffset) & FlagResetRegisterSupported) == 0)
                return false;
            register = new GenericAddress(table + ResetRegisterOffset);
            value = table[ResetValueOffset];
            return register.Address != 0 && register.Space is GenericAddress.SpaceSystemIo or GenericAddress.SpaceSystemMemory;
        }

        /// <summary>
        /// The PM1a or PM1b control register (#79), from its extended address when that is set, else its port. False on a hardware-reduced platform,
        /// and for PM1b where there is none.
        /// </summary>
        public static bool TryReadControl(byte* table, uint length, bool isB, out GenericAddress register) =>
            TryReadFixed(table, length, isB ? ControlBOffset : ControlAOffset, isB ? ExtendedControlBOffset : ExtendedControlAOffset, ControlLengthOffset, 2, out register);

        private static bool TryReadFixed(byte* table, uint length, int block, int extended, int blockLength, byte least, out GenericAddress register)
        {
            register = default;
            if (length < FlagsOffset + 4 || (LittleEndian.ReadUInt32(table + FlagsOffset) & FlagHardwareReduced) != 0 || table[blockLength] < least)
                return false;
            if (length >= extended + GenericAddress.Length)
            {
                register = new GenericAddress(table + extended);
                if (register.Address != 0 && (register.Space == GenericAddress.SpaceSystemMemory || (register.Space == GenericAddress.SpaceSystemIo && register.Address <= ushort.MaxValue)))
                    return true;
            }

            var port = LittleEndian.ReadUInt32(table + block);
            register = new GenericAddress(GenericAddress.SpaceSystemIo, port);
            return port is > 0 and <= ushort.MaxValue;
        }

        /// <summary>
        /// The status half of the PM1a or PM1b event registers (#109), which comes first. From its extended address when that is set, else its port.
        /// False on a hardware-reduced platform, and for PM1b where there is none.
        /// </summary>
        public static bool TryReadStatus(byte* table, uint length, bool isB, out GenericAddress register) =>
            TryReadFixed(table, length, isB ? EventBOffset : EventAOffset, isB ? ExtendedEventBOffset : ExtendedEventAOffset, EventLengthOffset, 4, out register);

        /// <summary>ARM_BOOT_ARCH (#58): how PSCI is reached on arm64; false when the FADT is too old to have it.</summary>
        public static bool TryReadArmBootFlags(byte* table, uint length, out ushort flags)
        {
            flags = 0;
            if (length < ArmBootFlagsOffset + 2)
                return false;
            flags = (ushort)(table[ArmBootFlagsOffset] | table[ArmBootFlagsOffset + 1] << 8);
            return true;
        }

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
