namespace DotKernel.Tests.Host.Infrastructure;

/// <summary>
/// Writes a minimal ELF64 little-endian image: header, string table, symbol table and three section
/// headers (null, .symtab, .strtab). Each field the parser checks can be set wrong on purpose.
/// </summary>
public sealed class ElfImageBuilder
{
    public const byte TypeFunction = 2;
    public const byte TypeObject = 1;

    private readonly List<(string Name, byte Type, ulong Value, ulong Size, uint? NameOffset)> _symbols = [];

    public byte Class { get; set; } = 2;

    public byte DataEncoding { get; set; } = 1;

    public ushort SectionHeaderSize { get; set; } = 64;

    public ulong SymbolEntrySize { get; set; } = 24;

    public uint SymbolTableLink { get; set; } = 2;

    public uint StringTableType { get; set; } = 3;

    /// <summary>When set, the string table ends without the last name's NUL.</summary>
    public bool TruncateLastName { get; set; }

    /// <summary>Added to the section-header offset, to point it past the image.</summary>
    public ulong SectionTableShift { get; set; }

    /// <summary>Replaces the section-header offset outright.</summary>
    public ulong? SectionTableOffset { get; set; }

    public ElfImageBuilder Function(string name, ulong value, ulong size) => Symbol(name, TypeFunction, value, size);

    public ElfImageBuilder Symbol(string name, byte type, ulong value, ulong size, uint? nameOffset = null)
    {
        _symbols.Add((name, type, value, size, nameOffset));
        return this;
    }

    public byte[] Build()
    {
        var strings = new ByteWriter().U8(0);
        var nameOffsets = new List<uint>();
        foreach (var symbol in _symbols)
        {
            nameOffsets.Add((uint)strings.Length);
            strings.Ascii(symbol.Name).U8(0);
        }

        var stringBytes = strings.ToArray();
        if (TruncateLastName)
            stringBytes = stringBytes[..^1];

        var symbols = new ByteWriter().Zeros(24);
        for (var i = 0; i < _symbols.Count; i++)
        {
            var symbol = _symbols[i];
            symbols.U32(symbol.NameOffset ?? nameOffsets[i]).U8(symbol.Type).U8(0).U16(1).U64(symbol.Value).U64(symbol.Size);
        }

        var symbolBytes = symbols.ToArray();
        const int headerSize = 64;
        var stringsOffset = headerSize;
        var symbolsOffset = Align(stringsOffset + stringBytes.Length);
        var sectionsOffset = Align(symbolsOffset + symbolBytes.Length);

        var image = new ByteWriter()
            .Bytes(0x7F, (byte)'E', (byte)'L', (byte)'F', Class, DataEncoding, 1).Zeros(9)
            .U16(2).U16(62).U32(1).U64(0).U64(0).U64(SectionTableOffset ?? (ulong)sectionsOffset + SectionTableShift)
            .U32(0).U16(headerSize).U16(0).U16(0).U16(SectionHeaderSize).U16(3).U16(0);
        image.Bytes(stringBytes).Zeros(symbolsOffset - image.Length).Bytes(symbolBytes).Zeros(sectionsOffset - image.Length);
        image.Zeros(64);
        Section(image, type: 2, (ulong)symbolsOffset, (ulong)symbolBytes.Length, SymbolTableLink, SymbolEntrySize);
        Section(image, type: StringTableType, (ulong)stringsOffset, (ulong)stringBytes.Length, 0, 0);
        return image.ToArray();
    }

    private static int Align(int value) => (value + 7) & ~7;

    private static void Section(ByteWriter image, uint type, ulong offset, ulong size, uint link, ulong entrySize) =>
        image.U32(0).U32(type).U64(0).U64(0).U64(offset).U64(size).U32(link).U32(0).U64(8).U64(entrySize);
}
