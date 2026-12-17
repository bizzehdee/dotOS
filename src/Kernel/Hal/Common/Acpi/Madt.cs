namespace DotKernel.Hal.Acpi
{
    // The Multiple APIC Description Table (ACPI spec, "Multiple APIC Description Table (MADT)"): the
    // local interrupt controller's address, flags, then interrupt controller structures, each starting
    // with a type byte and a length byte.
    internal readonly unsafe struct Madt
    {
        public const uint Signature = 0x4349_5041;     // "APIC"

        private const int EntriesOffset = 44;
        private const uint FlagPcatCompatible = 1;

        private readonly byte* _table;
        private readonly uint _length;

        private Madt(byte* table, uint length)
        {
            _table = table;
            _length = length;
        }

        public uint LocalInterruptControllerAddress => LittleEndian.ReadUInt32(_table + 36);

        /// <summary>PCAT_COMPAT: the machine also has dual 8259 PICs, which must be masked.</summary>
        public bool HasLegacyPics => (LittleEndian.ReadUInt32(_table + 40) & FlagPcatCompatible) != 0;

        public static bool TryRead(byte* table, uint length, out Madt madt)
        {
            madt = length >= EntriesOffset ? new Madt(table, length) : default;
            return length >= EntriesOffset;
        }

        public MadtEntries Entries => new(_table + EntriesOffset, _length - EntriesOffset);
    }
}
