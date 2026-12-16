namespace DotKernel.Hal.DeviceTree
{
    // Reads a flattened device tree blob (Devicetree Specification v0.4, chapter 5) held in memory: the
    // one the firmware describes the machine with, which Limine reports. The blob comes from outside the
    // kernel, so every offset and length is checked against the blob before it is read, without
    // overflow; every walk is bounded by the structure block's size and by MaxDepth. A malformed blob
    // yields "not found" instead of a fault. Only what CPU detection needs is here; platform discovery
    // comes with M9. Pure: compiled into the kernel and into tests/Host.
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
