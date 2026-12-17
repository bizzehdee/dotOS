namespace DotKernel.Hal.Acpi
{
    /// <summary>
    /// The System Resource Affinity Table (ACPICA <c>actbl3.h</c>; #25): which proximity domain (NUMA node)
    /// each processor belongs to. Entries whose enabled bit is clear are ignored (QEMU pads with them).
    /// </summary>
    internal readonly unsafe struct Srat
    {
        public const uint Signature = 0x5441_5253;     // "SRAT"

        private const uint EntriesOffset = 48;
        private const byte TypeLocalApic = 0;
        private const byte TypeX2Apic = 2;
        private const byte TypeGicc = 3;
        private const byte TypeRintc = 7;
        private const uint FlagEnabled = 1;

        private readonly byte* _table;
        private readonly uint _length;

        private Srat(byte* table, uint length)
        {
            _table = table;
            _length = length;
        }

        public static bool TryRead(byte* table, uint length, out Srat srat)
        {
            srat = length >= EntriesOffset ? new Srat(table, length) : default;
            return length >= EntriesOffset;
        }

        /// <summary>The node of the processor whose (x2)APIC ID is <paramref name="apicId"/> (types 0 and 2).</summary>
        public bool TryFindApicNode(uint apicId, out uint node)
        {
            node = 0;
            for (var offset = EntriesOffset; offset + 2 <= _length;)
            {
                var type = _table[offset];
                var length = _table[offset + 1];
                if (length < 2 || offset + length > _length)
                    return false;
                if (type == TypeLocalApic && length >= 16 && _table[offset + 3] == apicId && Enabled(offset + 4))
                {
                    node = _table[offset + 2] | ((uint)_table[offset + 9] << 8) | ((uint)_table[offset + 10] << 16) | ((uint)_table[offset + 11] << 24);
                    return true;
                }

                if (type == TypeX2Apic && length >= 24 && Read32(offset + 8) == apicId && Enabled(offset + 12))
                {
                    node = Read32(offset + 4);
                    return true;
                }

                offset += length;
            }

            return false;
        }

        /// <summary>The node of the processor whose ACPI UID is <paramref name="uid"/> (GICC type 3, RINTC type 7).</summary>
        public bool TryFindUidNode(uint uid, out uint node)
        {
            node = 0;
            for (var offset = EntriesOffset; offset + 2 <= _length;)
            {
                var type = _table[offset];
                var length = _table[offset + 1];
                if (length < 2 || offset + length > _length)
                    return false;
                if (type == TypeGicc && length >= 18 && Read32(offset + 6) == uid && Enabled(offset + 10))
                {
                    node = Read32(offset + 2);
                    return true;
                }

                if (type == TypeRintc && length >= 20 && Read32(offset + 8) == uid && Enabled(offset + 12))
                {
                    node = Read32(offset + 4);
                    return true;
                }

                offset += length;
            }

            return false;
        }

        private bool Enabled(uint flagsOffset) => (Read32(flagsOffset) & FlagEnabled) != 0;

        private uint Read32(uint offset) => LittleEndian.ReadUInt32(_table + offset);
    }
}
