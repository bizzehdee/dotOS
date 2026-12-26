namespace DotKernel.Hal.Acpi
{
    /// <summary>
    /// The IO Remapping Table (Arm DEN 0049E.f): nodes for PCI root complexes, SMMUs and reserved memory, tied together by lists of ID mappings.
    /// Here it says which stream of which SMMUv3 a PCI device of segment 0 is. Pure: tested on the host.
    /// </summary>
    internal readonly unsafe struct Iort
    {
        public const uint Signature = 0x5452_4F49;     // "IORT"

        private const uint HeaderBytes = 48;
        private const uint NodeHeaderBytes = 16;
        private const uint MappingBytes = 20;
        private const uint RangeBytes = 20;
        private const byte TypeRootComplex = 2;
        private const byte TypeSmmu = 4;
        private const byte TypeReservedMemory = 6;
        private const uint RootComplexBytes = 36;
        private const uint SmmuBytes = 68;
        private const uint ReservedMemoryBytes = 28;
        private const uint MaxStreams = 256;            // of one mapping of a reserved memory node

        private readonly byte* _table;
        private readonly uint _length;

        private Iort(byte* table, uint length)
        {
            _table = table;
            _length = length;
        }

        /// <summary>False when a node or one of its lists does not fit where it is.</summary>
        public static bool TryRead(byte* table, uint length, out Iort iort)
        {
            iort = new Iort(table, length);
            if (length < HeaderBytes)
                return false;
            var at = LittleEndian.ReadUInt32(table + 40);
            for (var left = LittleEndian.ReadUInt32(table + 36); left != 0; left--)
            {
                if (at > length || length - at < NodeHeaderBytes)
                    return false;
                uint bytes = LittleEndian.ReadUInt16(table + at + 1);
                var needed = table[at] switch
                {
                    TypeRootComplex => RootComplexBytes,
                    TypeSmmu => SmmuBytes,
                    TypeReservedMemory => ReservedMemoryBytes,
                    _ => NodeHeaderBytes,
                };
                if (bytes < needed || bytes > length - at || !IsListWhole(table + at, bytes, 8, 12, MappingBytes)
                    || (table[at] == TypeReservedMemory && !IsListWhole(table + at, bytes, 20, 24, RangeBytes)))
                    return false;
                at += bytes;
            }

            return true;
        }

        /// <param name="node">Names it to the other methods.</param>
        /// <param name="eventLine">The interrupt that says that there are events, 0 for none.</param>
        /// <param name="isCoherent">It looks in the CPU's caches, whatever its registers say.</param>
        public bool TryGetSmmu(int index, out uint node, out ulong registers, out uint eventLine, out bool isCoherent)
        {
            registers = 0;
            eventLine = 0;
            isCoherent = false;
            if (!TryFind(TypeSmmu, index, out node))
                return false;
            registers = LittleEndian.ReadUInt64(_table + node + 16);
            isCoherent = (LittleEndian.ReadUInt32(_table + node + 24) & 1) != 0;
            eventLine = LittleEndian.ReadUInt32(_table + node + 44);
            return true;
        }

        public bool TryFindStream(uint requesterId, uint smmu, out uint stream) => TryMap(requesterId, smmu, isBack: false, out stream);

        public bool TryFindRequester(uint stream, uint smmu, out uint requesterId) => TryMap(stream, smmu, isBack: true, out requesterId);

        /// <summary>
        /// The <paramref name="index"/>th pair of a device and a range of memory that it has to go on reaching; false past the last. A
        /// <paramref name="last"/> below <paramref name="first"/> is a pair without meaning.
        /// </summary>
        public bool TryGetReservation(int index, out uint requesterId, out ulong first, out ulong last)
        {
            requesterId = 0;
            first = 1;
            last = 0;
            for (var i = 0; TryFind(TypeReservedMemory, i, out var node); i++)
            {
                var ranges = LittleEndian.ReadUInt32(_table + node + 20);
                for (uint range = 0; range < ranges; range++)
                {
                    for (uint map = 0; TryGetMapping(node, map, out _, out var streams, out var stream, out var smmu); map++)
                    {
                        var count = streams < MaxStreams ? (int)streams : (int)MaxStreams;
                        if (index >= count)
                        {
                            index -= count;
                            continue;
                        }

                        var descriptor = _table + node + LittleEndian.ReadUInt32(_table + node + 24) + range * RangeBytes;
                        var bytes = LittleEndian.ReadUInt64(descriptor + 8);
                        if (TryFindRequester(stream + (uint)index, smmu, out requesterId) && bytes != 0)
                        {
                            first = LittleEndian.ReadUInt64(descriptor);
                            last = first + bytes - 1;
                        }

                        return true;
                    }
                }
            }

            return false;
        }

        // A list's count is at `countAt` of the node, and where it starts at `offsetAt`.
        private static bool IsListWhole(byte* node, uint bytes, uint countAt, uint offsetAt, uint entryBytes)
        {
            ulong count = LittleEndian.ReadUInt32(node + countAt);
            ulong offset = LittleEndian.ReadUInt32(node + offsetAt);
            return count == 0 || (offset >= NodeHeaderBytes && offset + count * entryBytes <= bytes);
        }

        private bool TryFind(byte type, int index, out uint node)
        {
            node = LittleEndian.ReadUInt32(_table + 40);
            for (var left = LittleEndian.ReadUInt32(_table + 36); left != 0; left--)
            {
                if (_table[node] == type && index-- == 0)
                    return true;
                node += LittleEndian.ReadUInt16(_table + node + 1);
            }

            return false;
        }

        // The count is stored less one.
        private bool TryGetMapping(uint node, uint index, out uint input, out ulong count, out uint output, out uint reference)
        {
            input = 0;
            count = 0;
            output = 0;
            reference = 0;
            if (index >= LittleEndian.ReadUInt32(_table + node + 8))
                return false;
            var mapping = _table + node + LittleEndian.ReadUInt32(_table + node + 12) + index * MappingBytes;
            input = LittleEndian.ReadUInt32(mapping);
            count = LittleEndian.ReadUInt32(mapping + 4) + 1UL;
            output = LittleEndian.ReadUInt32(mapping + 8);
            reference = LittleEndian.ReadUInt32(mapping + 12);
            return true;
        }

        private bool TryMap(uint id, uint smmu, bool isBack, out uint mapped)
        {
            mapped = 0;
            for (var i = 0; TryFind(TypeRootComplex, i, out var node); i++)
            {
                if (LittleEndian.ReadUInt32(_table + node + 28) != 0)
                    continue;
                for (uint map = 0; TryGetMapping(node, map, out var input, out var count, out var output, out var reference); map++)
                {
                    var from = isBack ? output : input;
                    if (reference != smmu || id < from || id - from >= count)
                        continue;
                    mapped = (isBack ? input : output) + (id - from);
                    return true;
                }
            }

            return false;
        }
    }
}
