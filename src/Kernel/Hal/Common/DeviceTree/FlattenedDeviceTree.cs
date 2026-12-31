namespace DotKernel.Hal.DeviceTree
{
    // Reads a flattened device tree blob (Devicetree Specification v0.4, chapter 5) held in memory: the
    // one the firmware describes the machine with, which Limine reports. The blob comes from outside the
    // kernel, so every offset and length is checked against the blob before it is read, without
    // overflow; every walk is bounded by the structure block's size and by MaxDepth. A malformed blob
    // yields "not found" instead of a fault. What CPU detection and M4's interrupt controllers, timers and
    // UARTs need is here; full platform discovery comes with M9. Pure: compiled into the kernel and into
    // tests/Host.
    internal readonly unsafe struct FlattenedDeviceTree
    {
        public const uint Magic = 0xD00DFEED;
        public const int MaxDepth = 32;

        private const uint HeaderSize = 40;
        private const uint SupportedVersion = 17;
        private const uint TokenBeginNode = 1;
        private const uint TokenEndNode = 2;
        private const uint TokenProperty = 3;
        private const uint TokenNop = 4;
        private const uint TokenEnd = 9;
        private const uint ReservationBytes = 16;

        private readonly byte* _blob;
        private readonly uint _structOffset;
        private readonly uint _structSize;
        private readonly uint _stringsOffset;
        private readonly uint _stringsSize;

        private FlattenedDeviceTree(byte* blob, uint structOffset, uint structSize, uint stringsOffset, uint stringsSize)
        {
            _blob = blob;
            _structOffset = structOffset;
            _structSize = structSize;
            _stringsOffset = stringsOffset;
            _stringsSize = stringsSize;
        }

        // Accepts a version 17 blob (the current format, which records the structure block's size)
        // whose header, structure block and strings block all lie inside min(totalsize, maxSize).
        public static bool TryOpen(byte* blob, ulong maxSize, out FlattenedDeviceTree tree)
        {
            tree = default;
            if (blob == null || maxSize < HeaderSize)
                return false;
            if (ReadBigEndian32(blob) != Magic)
                return false;

            var totalSize = ReadBigEndian32(blob + 4);
            var structOffset = ReadBigEndian32(blob + 8);
            var stringsOffset = ReadBigEndian32(blob + 12);
            var version = ReadBigEndian32(blob + 20);
            var lastCompatibleVersion = ReadBigEndian32(blob + 24);
            var stringsSize = ReadBigEndian32(blob + 32);
            var structSize = ReadBigEndian32(blob + 36);

            if (totalSize < HeaderSize || totalSize > maxSize)
                return false;
            if (version < SupportedVersion || lastCompatibleVersion > SupportedVersion)
                return false;
            if (!Fits(structOffset, structSize, totalSize) || !Fits(stringsOffset, stringsSize, totalSize))
                return false;
            if (structOffset % 4 != 0)
                return false;

            tree = new FlattenedDeviceTree(blob, structOffset, structSize, stringsOffset, stringsSize);
            return true;
        }

        /// <summary>
        /// The bytes from the start of the blob to the end of its structure or strings block, whichever
        /// ends later: what a copy needs, without the free space a blob may carry. The memory reservation
        /// map normally sits before both; only the Raspberry Pi's boot shim reads it (#128).
        /// </summary>
        public uint UsedSize
        {
            get
            {
                var structureEnd = _structOffset + _structSize;
                var stringsEnd = _stringsOffset + _stringsSize;
                return structureEnd > stringsEnd ? structureEnd : stringsEnd;
            }
        }

        /// <summary>Rewrites the totalsize field of a blob (a copy cut to <see cref="UsedSize"/>).</summary>
        public static void SetTotalSize(byte* blob, uint size)
        {
            blob[4] = (byte)(size >> 24);
            blob[5] = (byte)(size >> 16);
            blob[6] = (byte)(size >> 8);
            blob[7] = (byte)size;
        }

        // Finds the CPU node for a hart: a child of /cpus named "cpu" or "cpu@…" whose first reg
        // address (one or two cells) equals hartId.
        public bool TryFindCpuNode(ulong hartId, out DeviceTreeNode node)
        {
            node = default;
            uint offset = 0;
            var depth = 0;
            var cpusDepth = -1;
            while (TryReadToken(ref offset, out var token))
            {
                switch (token.Kind)
                {
                    case TokenBeginNode:
                        depth++;
                        if (depth > MaxDepth)
                            return false;
                        if (depth == 2 && NameEquals(token.Name, token.NameLength, "cpus"))
                            cpusDepth = depth;
                        else if (cpusDepth > 0 && depth == cpusDepth + 1 && IsCpuNodeName(token.Name, token.NameLength))
                        {
                            var candidate = new DeviceTreeNode(offset);
                            if (TryGetProperty(candidate, "reg", out var reg, out var regLength)
                                && TryReadFirstAddress(reg, regLength, out var address)
                                && address == hartId)
                            {
                                node = candidate;
                                return true;
                            }
                        }

                        break;
                    case TokenEndNode:
                        if (depth == 0)
                            return false;
                        if (depth == cpusDepth)
                            cpusDepth = -1;
                        depth--;
                        break;
                    case TokenEnd:
                        return false;
                }
            }

            return false;
        }

        // Finds a child of the root node by its exact name, such as "chosen".
        public bool TryFindTopLevelNode(string name, out DeviceTreeNode node)
        {
            node = default;
            uint offset = 0;
            var depth = 0;
            while (TryReadToken(ref offset, out var token))
            {
                switch (token.Kind)
                {
                    case TokenBeginNode:
                        depth++;
                        if (depth > MaxDepth)
                            return false;
                        if (depth == 2 && NameEquals(token.Name, token.NameLength, name))
                        {
                            node = new DeviceTreeNode(offset);
                            return true;
                        }

                        break;
                    case TokenEndNode:
                        if (depth == 0)
                            return false;
                        depth--;
                        break;
                    case TokenEnd:
                        return false;
                }
            }

            return false;
        }

        /// <summary>
        /// Finds the first node, in tree order, whose <c>compatible</c> list holds <paramref name="compatible"/>,
        /// with the <c>#address-cells</c> and <c>#size-cells</c> its <c>reg</c> uses: its parent's, or the
        /// defaults 2 and 1 (Devicetree Specification v0.4, 2.3.5).
        /// </summary>
        public bool TryFindCompatible(string compatible, out DeviceTreeNode node, out uint addressCells, out uint sizeCells) =>
            TryFindCompatible(compatible, 0, out node, out addressCells, out sizeCells);

        /// <summary>As the other overload, but the match after <paramref name="index"/> earlier ones.</summary>
        public bool TryFindCompatible(string compatible, int index, out DeviceTreeNode node, out uint addressCells, out uint sizeCells)
        {
            var ancestors = default(Ancestors);
            addressCells = sizeCells = 0;
            if (!TryFindCompatible(compatible, index, &ancestors, out node, out var depth))
                return false;
            addressCells = ancestors.AddressCells[depth - 1];
            sizeCells = ancestors.SizeCells[depth - 1];
            return true;
        }

        /// <summary>
        /// The first registers of the <paramref name="index"/>-th node whose <c>compatible</c> list holds
        /// <paramref name="compatible"/>, where the CPU reaches them: through the <c>ranges</c> of every bus above it
        /// (Devicetree Specification v0.4, 2.3.8). False also when a bus on the way has none for them.
        /// </summary>
        public bool TryFindRegisters(string compatible, int index, out DeviceTreeNode node, out ulong address, out ulong size)
        {
            var ancestors = default(Ancestors);
            address = size = 0;
            if (!TryFindCompatible(compatible, index, &ancestors, out node, out var depth)
                || !TryReadReg(node, 0, ancestors.AddressCells[depth - 1], ancestors.SizeCells[depth - 1], out address, out size))
                return false;
            // The root, at depth 1, is the CPU's own address space.
            for (var bus = depth - 1; bus > 1; bus--)
            {
                if (!TryTranslate(&ancestors, bus, size, ref address))
                    return false;
            }

            return true;
        }

        // From the addresses that the bus's children use to those of the bus itself. Empty ranges: they are the same.
        private static bool TryTranslate(Ancestors* ancestors, int bus, ulong size, ref ulong address)
        {
            var ranges = (byte*)ancestors->Ranges[bus];
            var length = ancestors->RangesLength[bus];
            if (ranges == null)
                return false;
            if (length == 0)
                return true;
            var childCells = ancestors->AddressCells[bus];
            var parentCells = ancestors->AddressCells[bus - 1];
            var sizeCells = ancestors->SizeCells[bus];
            if (childCells is 0 or > 2 || parentCells is 0 or > 2 || sizeCells is 0 or > 2)
                return false;
            var entryBytes = (childCells + parentCells + sizeCells) * 4;
            for (uint at = 0; Fits(at, entryBytes, length); at += entryBytes)
            {
                var child = ReadCells(ranges + at, childCells);
                var parent = ReadCells(ranges + at + childCells * 4, parentCells);
                var bytes = ReadCells(ranges + at + (childCells + parentCells) * 4, sizeCells);
                if (address < child || !Fits(address - child, size, bytes))
                    continue;
                address = parent + (address - child);
                return true;
            }

            return false;
        }

        // The node is at the depth given; the cells and the ranges of the nodes above it are at the depths before that.
        private bool TryFindCompatible(string compatible, int index, Ancestors* ancestors, out DeviceTreeNode node, out int depth)
        {
            node = default;
            uint offset = 0;
            depth = 0;
            var nodeOffset = 0u;
            while (TryReadToken(ref offset, out var token))
            {
                switch (token.Kind)
                {
                    case TokenBeginNode:
                        depth++;
                        if (depth > MaxDepth)
                            return false;
                        ancestors->AddressCells[depth] = 2;
                        ancestors->SizeCells[depth] = 1;
                        ancestors->Ranges[depth] = 0;
                        nodeOffset = offset;
                        break;
                    case TokenProperty:
                        if (depth == 0)
                            return false;
                        if (NameEquals(token.Name, token.NameLength, "#address-cells") && token.ValueLength == 4)
                        {
                            ancestors->AddressCells[depth] = ReadBigEndian32(token.Value);
                        }
                        else if (NameEquals(token.Name, token.NameLength, "#size-cells") && token.ValueLength == 4)
                        {
                            ancestors->SizeCells[depth] = ReadBigEndian32(token.Value);
                        }
                        else if (NameEquals(token.Name, token.NameLength, "ranges"))
                        {
                            ancestors->Ranges[depth] = (ulong)token.Value;
                            ancestors->RangesLength[depth] = token.ValueLength;
                        }
                        else if (depth > 1 && NameEquals(token.Name, token.NameLength, "compatible")
                            && ListContains(token.Value, token.ValueLength, compatible) && index-- == 0)
                        {
                            node = new DeviceTreeNode(nodeOffset);
                            return true;
                        }

                        break;
                    case TokenEndNode:
                        if (depth == 0)
                            return false;
                        depth--;
                        break;
                    case TokenEnd:
                        return false;
                }
            }

            return false;
        }

        private struct Ancestors
        {
            public fixed uint AddressCells[MaxDepth + 1];
            public fixed uint SizeCells[MaxDepth + 1];
            public fixed ulong Ranges[MaxDepth + 1];
            public fixed uint RangesLength[MaxDepth + 1];
        }

        /// <summary>The root node, whose children are found by <see cref="TryGetChild"/>.</summary>
        public bool TryGetRoot(out DeviceTreeNode node)
        {
            uint offset = 0;
            while (TryReadToken(ref offset, out var token))
            {
                if (token.Kind == TokenNop)
                    continue;
                node = new DeviceTreeNode(offset);
                return token.Kind == TokenBeginNode;
            }

            node = default;
            return false;
        }

        /// <summary>Entry <paramref name="index"/> of the memory reservation block: memory that is not free.</summary>
        public bool TryGetReservation(int index, out ulong address, out ulong size)
        {
            address = size = 0;
            var totalSize = ReadBigEndian32(_blob + 4);
            var block = ReadBigEndian32(_blob + 16);
            for (var i = 0; i <= index; i++)
            {
                var at = block + (ulong)i * ReservationBytes;
                if (!Fits(at, ReservationBytes, totalSize))
                    return false;
                address = ReadCells(_blob + at, 2);
                size = ReadCells(_blob + at + 8, 2);
                if (address == 0 && size == 0)
                    return false;
            }

            return index >= 0;
        }

        /// <summary>The node whose <c>phandle</c> property is <paramref name="phandle"/>.</summary>
        public bool TryFindByPhandle(uint phandle, out DeviceTreeNode node)
        {
            node = default;
            uint offset = 0;
            var depth = 0;
            var nodeOffset = 0u;
            while (TryReadToken(ref offset, out var token))
            {
                switch (token.Kind)
                {
                    case TokenBeginNode:
                        if (++depth > MaxDepth)
                            return false;
                        nodeOffset = offset;
                        break;
                    case TokenProperty:
                        if (token.ValueLength == 4 && NameEquals(token.Name, token.NameLength, "phandle")
                            && ReadBigEndian32(token.Value) == phandle)
                        {
                            node = new DeviceTreeNode(nodeOffset);
                            return true;
                        }

                        break;
                    case TokenEndNode:
                        if (depth-- == 0)
                            return false;
                        break;
                    case TokenEnd:
                        return false;
                }
            }

            return false;
        }

        /// <summary>A direct child of <paramref name="parent"/> named <paramref name="name"/> or <c>name@…</c>.</summary>
        public bool TryFindChild(DeviceTreeNode parent, string name, out DeviceTreeNode child) => TryFindChild(parent, name, exact: false, out child);

        /// <summary>
        /// As <see cref="TryFindChild(DeviceTreeNode, string, out DeviceTreeNode)"/>, but <paramref name="exact"/> compares the
        /// whole name, unit address included (<c>serial@10000000</c>), as a path's components are written.
        /// </summary>
        public bool TryFindChild(DeviceTreeNode parent, string name, bool exact, out DeviceTreeNode child)
        {
            child = default;
            var offset = parent.BodyOffset;
            var depth = 0;
            while (TryReadToken(ref offset, out var token))
            {
                switch (token.Kind)
                {
                    case TokenBeginNode:
                        if (++depth > MaxDepth)
                            return false;
                        if (depth == 1 && (exact ? NameEquals(token.Name, token.NameLength, name) : NameMatchesUnit(token.Name, token.NameLength, name)))
                        {
                            child = new DeviceTreeNode(offset);
                            return true;
                        }

                        break;
                    case TokenEndNode:
                        if (depth-- == 0)
                            return false;           // the parent's own end
                        break;
                    case TokenEnd:
                        return false;
                }
            }

            return false;
        }

        /// <summary>
        /// The <paramref name="index"/>-th direct child of <paramref name="parent"/> (0 first), with its name
        /// split into a prefix and a trailing decimal number: <c>core12</c> gives prefix length 4 and number
        /// 12; a name without one gives number -1. For trees such as <c>/cpus/cpu-map</c>, whose child names
        /// carry their index.
        /// </summary>
        public bool TryGetChild(DeviceTreeNode parent, int index, out DeviceTreeNode child, out NodeName name)
        {
            child = default;
            name = default;
            var offset = parent.BodyOffset;
            var depth = 0;
            var seen = 0;
            while (TryReadToken(ref offset, out var token))
            {
                switch (token.Kind)
                {
                    case TokenBeginNode:
                        if (++depth > MaxDepth)
                            return false;
                        if (depth == 1 && seen++ == index)
                        {
                            child = new DeviceTreeNode(offset);
                            name = new NodeName(token.Name, token.NameLength);
                            return true;
                        }

                        break;
                    case TokenEndNode:
                        if (depth-- == 0)
                            return false;
                        break;
                    case TokenEnd:
                        return false;
                }
            }

            return false;
        }

        /// <summary>
        /// Reads entry <paramref name="index"/> of a node's <c>reg</c>, each entry being
        /// <paramref name="addressCells"/> cells of address then <paramref name="sizeCells"/> of size (at
        /// most two each). False when the property is missing or too short.
        /// </summary>
        public bool TryReadReg(DeviceTreeNode node, int index, uint addressCells, uint sizeCells, out ulong address, out ulong size)
        {
            address = size = 0;
            if (index < 0 || addressCells is 0 or > 2 || sizeCells > 2 || !TryGetProperty(node, "reg", out var reg, out var length))
                return false;

            var entryBytes = (addressCells + sizeCells) * 4;
            if (!Fits((ulong)index * entryBytes, entryBytes, length))
                return false;

            var entry = reg + (uint)index * entryBytes;
            address = ReadCells(entry, addressCells);
            size = ReadCells(entry + addressCells * 4, sizeCells);
            return true;
        }

        /// <summary>Reads cell <paramref name="index"/> (32 bits) of property <paramref name="name"/>.</summary>
        public bool TryReadCell(DeviceTreeNode node, string name, int index, out uint value)
        {
            value = 0;
            if (index < 0 || !TryGetProperty(node, name, out var cells, out var length) || !Fits((ulong)index * 4, 4, length))
                return false;
            value = ReadBigEndian32(cells + index * 4);
            return true;
        }

        // Reads a property of a node. A node's properties come before its subnodes, so the search
        // stops at the first subnode or at the node's end.
        public bool TryGetProperty(DeviceTreeNode node, string name, out byte* value, out uint length)
        {
            value = null;
            length = 0;
            var offset = node.BodyOffset;
            while (TryReadToken(ref offset, out var token))
            {
                if (token.Kind == TokenNop)
                    continue;
                if (token.Kind != TokenProperty)
                    return false;
                if (NameEquals(token.Name, token.NameLength, name))
                {
                    value = token.Value;
                    length = token.ValueLength;
                    return true;
                }
            }

            return false;
        }

        // Reads the token at offset (within the structure block) and moves offset past it.
        private bool TryReadToken(ref uint offset, out Token token)
        {
            token = default;
            if (!Fits(offset, 4, _structSize))
                return false;
            var structure = _blob + _structOffset;
            var kind = ReadBigEndian32(structure + offset);
            offset += 4;
            switch (kind)
            {
                case TokenBeginNode:
                {
                    // The unit name, NUL-terminated inside the structure block, then padding to 4 bytes.
                    var start = offset;
                    while (offset < _structSize && structure[offset] != 0)
                        offset++;
                    if (offset >= _structSize)
                        return false;
                    token = new Token(kind, structure + start, offset - start, null, 0);
                    return TryAlign(ref offset, offset + 1);
                }
                case TokenProperty:
                {
                    if (!Fits(offset, 8, _structSize))
                        return false;
                    var valueLength = ReadBigEndian32(structure + offset);
                    var nameOffset = ReadBigEndian32(structure + offset + 4);
                    offset += 8;
                    if (!Fits(offset, valueLength, _structSize))
                        return false;
                    if (!TryString(nameOffset, out var name, out var nameLength))
                        return false;
                    token = new Token(kind, name, nameLength, structure + offset, valueLength);
                    return TryAlign(ref offset, offset + valueLength);
                }
                case TokenEndNode:
                case TokenNop:
                case TokenEnd:
                    token = new Token(kind, null, 0, null, 0);
                    return true;
                default:
                    return false;
            }
        }

        // A NUL-terminated name in the strings block.
        private bool TryString(uint offset, out byte* name, out uint length)
        {
            name = null;
            length = 0;
            if (offset >= _stringsSize)
                return false;
            var strings = _blob + _stringsOffset;
            var end = offset;
            while (end < _stringsSize && strings[end] != 0)
                end++;
            if (end >= _stringsSize)
                return false;
            name = strings + offset;
            length = end - offset;
            return true;
        }

        // Moves offset to next, rounded up to 4 bytes, if that stays inside the structure block.
        private bool TryAlign(ref uint offset, ulong next)
        {
            var aligned = (next + 3) & ~3UL;
            if (aligned > _structSize)
                return false;
            offset = (uint)aligned;
            return true;
        }

        private static bool TryReadFirstAddress(byte* reg, uint length, out ulong address)
        {
            address = 0;
            if (length == 4)
            {
                address = ReadBigEndian32(reg);
                return true;
            }

            if (length >= 8)
            {
                address = ((ulong)ReadBigEndian32(reg) << 32) | ReadBigEndian32(reg + 4);
                return true;
            }

            return false;
        }

        private static ulong ReadCells(byte* cells, uint count) => count switch
        {
            0 => 0,
            1 => ReadBigEndian32(cells),
            _ => ((ulong)ReadBigEndian32(cells) << 32) | ReadBigEndian32(cells + 4),
        };

        // Whether a string-list property (NUL-terminated strings back to back) holds expected exactly.
        private static bool ListContains(byte* list, uint length, string expected)
        {
            uint start = 0;
            while (start < length)
            {
                var end = start;
                while (end < length && list[end] != 0)
                    end++;
                if (NameEquals(list + start, end - start, expected))
                    return true;
                start = end + 1;
            }

            return false;
        }

        // "name" or "name@unit".
        private static bool NameMatchesUnit(byte* name, uint length, string expected)
        {
            var unit = length;
            for (uint i = 0; i < length; i++)
            {
                if (name[i] == (byte)'@')
                {
                    unit = i;
                    break;
                }
            }

            return NameEquals(name, unit, expected);
        }

        private static bool IsCpuNodeName(byte* name, uint length)
        {
            if (length < 3 || name[0] != (byte)'c' || name[1] != (byte)'p' || name[2] != (byte)'u')
                return false;
            return length == 3 || name[3] == (byte)'@';
        }

        private static bool NameEquals(byte* name, uint length, string expected)
        {
            if (length != (uint)expected.Length)
                return false;
            for (var i = 0; i < expected.Length; i++)
            {
                if (name[i] != (byte)expected[i])
                    return false;
            }

            return true;
        }

        private static bool Fits(ulong offset, ulong length, ulong size) => offset <= size && length <= size - offset;

        private static uint ReadBigEndian32(byte* p) => ((uint)p[0] << 24) | ((uint)p[1] << 16) | ((uint)p[2] << 8) | p[3];

        private readonly struct Token
        {
            public Token(uint kind, byte* name, uint nameLength, byte* value, uint valueLength)
            {
                Kind = kind;
                Name = name;
                NameLength = nameLength;
                Value = value;
                ValueLength = valueLength;
            }

            public uint Kind { get; }
            public byte* Name { get; }
            public uint NameLength { get; }
            public byte* Value { get; }
            public uint ValueLength { get; }
        }
    }
}
