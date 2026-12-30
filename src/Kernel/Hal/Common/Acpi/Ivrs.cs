namespace DotKernel.Hal.Acpi
{
    /// <summary>
    /// The I/O Virtualization Reporting Structure (AMD's IOMMU specification 48882 revision 3.05, chapter 5): which IOMMU is where, which
    /// devices are behind it, and which memory a device goes on using that the firmware set up. Blocks of a type and a length. A unit may
    /// have several blocks, one for each age of system software; the newest counts. Pure: tested on the host.
    /// </summary>
    internal readonly unsafe struct Ivrs
    {
        public const uint Signature = 0x5352_5649;     // "IVRS"

        private const uint FirstBlock = 48;
        private const uint InformationAt = 36;
        private const byte UnitOld = 0x10;
        private const byte UnitWithFeatures = 0x11;
        private const byte UnitWithNames = 0x40;
        private const byte MemoryOfAll = 0x20;
        private const byte MemoryOfOne = 0x21;
        private const byte MemoryOfRange = 0x22;
        private const uint MemoryBytes = 32;
        private const byte MemoryReadable = 2;
        private const byte MemoryWritable = 4;
        private const byte MemoryExcluded = 8;

        private const byte All = 1;
        private const byte One = 2;
        private const byte RangeStart = 3;
        private const byte RangeEnd = 4;
        private const byte AliasedOne = 66;
        private const byte AliasedRangeStart = 67;
        private const byte ExtendedOne = 70;
        private const byte ExtendedRangeStart = 71;
        private const byte FirstVariable = 128;
        private const byte Named = 0xF0;
        private const uint NamedIdLength = 21;          // where its length is
        private const uint NamedBytes = 22;             // without that id

        // A bus: a wider range than that is not looked through for the devices that are there.
        private const int MaxMemoryRange = 256;

        private readonly byte* _table;
        private readonly uint _length;
        private readonly delegate*<uint, uint, uint> _readConfiguration;

        private Ivrs(byte* table, uint length, delegate*<uint, uint, uint> readConfiguration)
        {
            _table = table;
            _length = length;
            _readConfiguration = readConfiguration;
        }

        /// <summary>How many bits an address may have that a device uses; 48 when the table does not say.</summary>
        public int AddressBits
        {
            get
            {
                var bits = (int)(LittleEndian.ReadUInt32(_table + InformationAt) >> 15) & 0x7F;
                return bits is 32 or 40 ? bits : 48;    // four levels of tables end there
            }
        }

        /// <summary>False when a block, or a device entry in one, does not fit where it is.</summary>
        /// <param name="readConfiguration">32 bits of a function's configuration space, by requester id and offset; all ones for none.</param>
        public static bool TryRead(byte* table, uint length, delegate*<uint, uint, uint> readConfiguration, out Ivrs ivrs)
        {
            ivrs = new Ivrs(table, length, readConfiguration);
            if (length < FirstBlock)
                return false;
            var at = FirstBlock;
            while (ivrs.TryNext(ref at, out var block, out var bytes))
            {
                if (IsUnit(block) ? !AreEntriesWhole(block, bytes) : IsMemory(block) && bytes < MemoryBytes)
                    return false;
            }

            return at == length;
        }

        /// <summary>The <paramref name="index"/>th unit; false past the last.</summary>
        /// <param name="function">Its own requester id.</param>
        /// <param name="capability">Where its capability is in the configuration space of that function.</param>
        /// <param name="flags">What the firmware recommends for its control register: Table 86.</param>
        public bool TryGetUnit(int index, out ulong registers, out uint function, out uint capability, out byte flags)
        {
            registers = 0;
            function = 0;
            capability = 0;
            flags = 0;
            if (!TryFindUnit(index, out var unit, out _))
                return false;
            registers = LittleEndian.ReadUInt64(unit + 8);
            function = LittleEndian.ReadUInt16(unit + 4);
            capability = LittleEndian.ReadUInt16(unit + 6);
            flags = unit[1];
            return true;
        }

        /// <summary>
        /// Whether a device of segment 0 is behind that unit. <paramref name="settings"/> are the ones that the firmware has for its entry
        /// (Table 95).
        /// </summary>
        public bool IsBehind(int index, uint requesterId, out byte settings)
        {
            settings = 0;
            if (requesterId > 0xFFFF || !TryFindUnit(index, out var unit, out var bytes) || LittleEndian.ReadUInt16(unit + 16) != 0)
                return false;
            var isAll = false;
            for (var at = EntriesOf(unit); at < bytes; at += EntryBytes(unit + at, bytes - at))
            {
                var entry = unit + at;
                uint first = LittleEndian.ReadUInt16(entry + 1);
                switch (entry[0])
                {
                    case All:
                        isAll = true;
                        settings = entry[3];
                        break;
                    case One or AliasedOne or ExtendedOne or Named when first == requesterId:
                        settings = entry[3];
                        return true;
                    case RangeStart or AliasedRangeStart or ExtendedRangeStart:
                        var next = at + EntryBytes(entry, bytes - at);
                        if (next < bytes && unit[next] == RangeEnd && requesterId >= first && requesterId <= LittleEndian.ReadUInt16(unit + next + 1))
                        {
                            settings = entry[3];
                            return true;
                        }

                        break;
                }
            }

            return isAll;
        }

        /// <summary>
        /// The <paramref name="index"/>th pair of a device and a range of memory that it has to go on reaching; false past the last. A
        /// <paramref name="last"/> below <paramref name="first"/> is a range that no device can be named for.
        /// </summary>
        public bool TryGetReservation(int index, out uint requesterId, out ulong first, out ulong last)
        {
            requesterId = 0;
            first = 1;
            last = 0;
            var at = FirstBlock;
            while (TryNext(ref at, out var block, out _))
            {
                if (!IsMemory(block) || (block[1] & (MemoryReadable | MemoryWritable | MemoryExcluded)) == 0)
                    continue;
                uint from = LittleEndian.ReadUInt16(block + 4);
                uint to = block[0] == MemoryOfRange ? LittleEndian.ReadUInt16(block + 6) : from;
                var isNamed = block[0] != MemoryOfAll && to >= from && to - from < MaxMemoryRange;
                for (var id = from; isNamed && id <= to; id++)
                {
                    if ((block[0] == MemoryOfRange && _readConfiguration(id, 0) == uint.MaxValue) || index-- != 0)
                        continue;
                    requesterId = id;
                    var start = LittleEndian.ReadUInt64(block + 16);
                    var bytes = LittleEndian.ReadUInt64(block + 24);
                    if (bytes != 0 && start + bytes > start)
                    {
                        first = start;
                        last = start + bytes - 1;
                    }

                    return true;
                }

                if (!isNamed && index-- == 0)
                    return true;
            }

            return false;
        }

        private static bool IsUnit(byte* block) => block[0] is UnitOld or UnitWithFeatures or UnitWithNames;

        private static bool IsMemory(byte* block) => block[0] is MemoryOfAll or MemoryOfOne or MemoryOfRange;

        private static uint EntriesOf(byte* unit) => unit[0] == UnitOld ? 24U : 40;

        private static bool AreEntriesWhole(byte* unit, uint bytes)
        {
            var at = EntriesOf(unit);
            while (at < bytes)
            {
                var entry = EntryBytes(unit + at, bytes - at);
                if (entry == 0 || entry > bytes - at)
                    return false;
                at += entry;
            }

            return at == bytes;
        }

        // 0 for one that does not say or whose length is not there.
        private static uint EntryBytes(byte* entry, uint left) =>
            entry[0] < 64 ? 4
            : entry[0] < FirstVariable ? 8
            : entry[0] != Named || left < NamedBytes ? 0
            : NamedBytes + entry[NamedIdLength];

        private bool TryNext(ref uint at, out byte* block, out uint bytes)
        {
            block = _table + at;
            bytes = 0;
            if (_length - at < 4)
                return false;
            bytes = LittleEndian.ReadUInt16(block + 2);
            if (bytes < 4 || bytes > _length - at)
                return false;
            at += bytes;
            return true;
        }

        private bool TryFindUnit(int index, out byte* unit, out uint bytes)
        {
            for (var at = FirstBlock; TryNext(ref at, out unit, out bytes);)
            {
                if (IsUnit(unit) && !HasNewer(unit) && index-- == 0)
                    return true;
            }

            return false;
        }

        private bool HasNewer(byte* unit)
        {
            for (var at = FirstBlock; TryNext(ref at, out var other, out _);)
            {
                if (IsUnit(other) && other[0] > unit[0] && LittleEndian.ReadUInt16(other + 4) == LittleEndian.ReadUInt16(unit + 4)
                    && LittleEndian.ReadUInt16(other + 16) == LittleEndian.ReadUInt16(unit + 16))
                    return true;
            }

            return false;
        }
    }
}
