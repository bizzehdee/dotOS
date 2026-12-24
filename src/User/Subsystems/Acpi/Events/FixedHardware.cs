#nullable enable
using DotKernel.AcpiSubsystem.Aml;

namespace DotKernel.AcpiSubsystem.Events
{
    /// <summary>A block of registers the FADT names.</summary>
    internal readonly struct EventBlock
    {
        public EventBlock(AmlSpace space, ulong address, int bytes)
        {
            Space = space;
            Address = address;
            Bytes = bytes;
        }

        public AmlSpace Space { get; }

        public ulong Address { get; }

        /// <summary>0 when the platform has no such block.</summary>
        public int Bytes { get; }

        public bool Exists => Bytes != 0;
    }

    /// <summary>What the FADT says of the platform's events (#66; ACPI 6.x, "FADT Format" and "ACPI Hardware Register Model").</summary>
    internal sealed class FixedHardware
    {
        private const int SmiCommandOffset = 48;
        private const int EnableOffset = 52;
        private const int EventLengthOffset = 88;
        private const int ControlLengthOffset = 89;
        private const int General0LengthOffset = 92;
        private const int General1LengthOffset = 93;
        private const int General1BaseOffset = 94;
        private const int FlagsOffset = 112;
        private const int LeastBytes = 116;
        private const int AddressInGeneric = 4;
        private const int GenericBytes = 12;

        private const uint NoFixedPowerButton = 1 << 4;
        private const uint NoFixedSleepButton = 1 << 5;
        private const uint HardwareReduced = 1 << 20;

        private FixedHardware(byte[] table)
        {
            var flags = AmlTables.ReadUInt32(table, FlagsOffset);
            HasPowerButton = (flags & NoFixedPowerButton) == 0;
            HasSleepButton = (flags & NoFixedSleepButton) == 0;
            SmiCommand = AmlTables.ReadUInt32(table, SmiCommandOffset);
            EnableValue = table[EnableOffset];
            EventA = Block(table, 56, 148, table[EventLengthOffset]);
            EventB = Block(table, 60, 160, table[EventLengthOffset]);
            ControlA = Block(table, 64, 172, table[ControlLengthOffset]);
            ControlB = Block(table, 68, 184, table[ControlLengthOffset]);
            General0 = Block(table, 80, 220, table[General0LengthOffset]);
            General1 = Block(table, 84, 232, table[General1LengthOffset]);
            General1Base = table[General1BaseOffset];
        }

        /// <summary>The buttons that are bits of the fixed registers rather than devices of the namespace.</summary>
        public bool HasPowerButton { get; }

        public bool HasSleepButton { get; }

        /// <summary>The port that takes <see cref="EnableValue"/> to give the hardware to the system; 0 when it always has it.</summary>
        public ulong SmiCommand { get; }

        public byte EnableValue { get; }

        public EventBlock EventA { get; }

        public EventBlock EventB { get; }

        public EventBlock ControlA { get; }

        public EventBlock ControlB { get; }

        public EventBlock General0 { get; }

        public EventBlock General1 { get; }

        /// <summary>The number of the second block's first event.</summary>
        public int General1Base { get; }

        /// <summary>Null on a hardware-reduced platform, whose events come from devices, and without a valid table.</summary>
        public static FixedHardware? Read(byte[]? table) =>
            table == null || table.Length < LeastBytes || (AmlTables.ReadUInt32(table, FlagsOffset) & HardwareReduced) != 0 ? null : new FixedHardware(table);

        // The extended address when the table has one, otherwise the port.
        private static EventBlock Block(byte[] table, int port, int extended, int bytes)
        {
            if (bytes < 2)
                return default;
            if (table.Length >= extended + GenericBytes)
            {
                var space = (AmlSpace)table[extended];
                var address = AmlTables.ReadUInt32(table, extended + AddressInGeneric) | (ulong)AmlTables.ReadUInt32(table, extended + AddressInGeneric + 4) << 32;
                if (address != 0 && space is (AmlSpace.SystemMemory or AmlSpace.SystemIo))
                    return new EventBlock(space, address, bytes);
            }

            var first = AmlTables.ReadUInt32(table, port);
            return first == 0 ? default : new EventBlock(AmlSpace.SystemIo, first, bytes);
        }
    }
}
