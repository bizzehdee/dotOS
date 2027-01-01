namespace DotKernel.Core.Debug
{
    // Looks up function and data symbols in an ELF64 little-endian image held in memory: the kernel's own file,
    // as Limine loaded it. Every offset is checked against the image before it is read, without
    // overflow, and every loop is bounded by counts the checks have accepted, so a corrupt image yields
    // no symbol instead of a fault. Pure: compiled into the kernel and into tests/Host.
    internal readonly unsafe struct ElfSymbolTable
    {
        private const int HeaderSize = 64;
        private const int SectionHeaderSize = 64;
        private const int SymbolSize = 24;
        private const byte ClassElf64 = 2;
        private const byte DataLittleEndian = 1;
        private const uint SectionSymbolTable = 2;
        private const uint SectionStringTable = 3;
        private const byte SymbolTypeObject = 1;
        private const byte SymbolTypeFunction = 2;

        // The longest name an int length can describe (the kernel's corlib has no int.MaxValue).
        private const ulong MaxNameLength = 0x7FFF_FFFF;

        private readonly byte* _image;
        private readonly ulong _symbols;
        private readonly ulong _symbolCount;
        private readonly ulong _strings;
        private readonly ulong _stringsSize;

        private ElfSymbolTable(byte* image, ulong symbols, ulong symbolCount, ulong strings, ulong stringsSize)
        {
            _image = image;
            _symbols = symbols;
            _symbolCount = symbolCount;
            _strings = strings;
            _stringsSize = stringsSize;
        }

        public ulong SymbolCount => _symbolCount;

        public static bool TryOpen(byte* image, ulong size, out ElfSymbolTable table)
        {
            table = default;
            if (image == null || size < HeaderSize)
                return false;
            if (image[0] != 0x7F || image[1] != (byte)'E' || image[2] != (byte)'L' || image[3] != (byte)'F')
                return false;
            if (image[4] != ClassElf64 || image[5] != DataLittleEndian)
                return false;

            var sectionTable = ReadU64(image + 0x28);
            var sectionEntrySize = ReadU16(image + 0x3A);
            ulong sectionCount = ReadU16(image + 0x3C);
            if (sectionEntrySize != SectionHeaderSize || sectionCount == 0)
                return false;
            if (!Fits(sectionTable, sectionCount * SectionHeaderSize, size))
                return false;

            for (ulong i = 0; i < sectionCount; i++)
            {
                var section = image + sectionTable + i * SectionHeaderSize;
                if (ReadU32(section + 4) != SectionSymbolTable)
                    continue;

                var symbols = ReadU64(section + 24);
                var symbolsSize = ReadU64(section + 32);
                var link = ReadU32(section + 40);
                if (ReadU64(section + 56) != SymbolSize || symbolsSize % SymbolSize != 0)
                    return false;
                if (!Fits(symbols, symbolsSize, size) || link >= sectionCount)
                    return false;

                var stringSection = image + sectionTable + link * (ulong)SectionHeaderSize;
                if (ReadU32(stringSection + 4) != SectionStringTable)
                    return false;
                var strings = ReadU64(stringSection + 24);
                var stringsSize = ReadU64(stringSection + 32);
                if (!Fits(strings, stringsSize, size))
                    return false;

                table = new ElfSymbolTable(image, symbols, symbolsSize / SymbolSize, strings, stringsSize);
                return true;
            }

            return false;
        }

        // The first function symbol, in table order, whose [value, value + size) holds `address`.
        public bool TryFind(ulong address, out ElfSymbol symbol) => TryFind(address, SymbolTypeFunction, out symbol);

        // The same for data symbols, such as the MethodTables ILC names _ZTV<length><type>.
        public bool TryFindData(ulong address, out ElfSymbol symbol) => TryFind(address, SymbolTypeObject, out symbol);

        private bool TryFind(ulong address, byte type, out ElfSymbol symbol)
        {
            symbol = default;
            // Entry 0 is the reserved null symbol.
            for (ulong i = 1; i < _symbolCount; i++)
            {
                var entry = _image + _symbols + i * SymbolSize;
                if ((entry[4] & 0xF) != type)
                    continue;
                var value = ReadU64(entry + 8);
                var size = ReadU64(entry + 16);
                // ILC leaves the size out for the MethodTable of a type with references in it: such a symbol is for its own address alone.
                var isNamed = size != 0 ? address >= value && address - value < size : type == SymbolTypeObject && address == value;
                if (!isNamed)
                    continue;
                if (!TryReadName(ReadU32(entry), out var name, out var nameLength))
                    continue;

                symbol = new ElfSymbol(name, nameLength, value, size);
                return true;
            }

            return false;
        }

        // A name must start inside the string table and end with a NUL inside it.
        private bool TryReadName(uint offset, out byte* name, out int length)
        {
            name = null;
            length = 0;
            if (offset >= _stringsSize)
                return false;
            var start = _image + _strings + offset;
            var limit = _stringsSize - offset;
            for (ulong i = 0; i < limit && i < MaxNameLength; i++)
            {
                if (start[i] == 0)
                {
                    name = start;
                    length = (int)i;
                    return true;
                }
            }

            return false;
        }

        private static bool Fits(ulong offset, ulong length, ulong size) => offset <= size && length <= size - offset;

        // Byte by byte: ELF offsets need not be aligned for the field read.
        private static ushort ReadU16(byte* p) => (ushort)(p[0] | (p[1] << 8));

        private static uint ReadU32(byte* p) => p[0] | ((uint)p[1] << 8) | ((uint)p[2] << 16) | ((uint)p[3] << 24);

        private static ulong ReadU64(byte* p) => ReadU32(p) | ((ulong)ReadU32(p + 4) << 32);
    }
}
