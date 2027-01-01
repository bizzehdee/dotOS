using System.Buffers.Binary;
using System.Text;

namespace DotOS.CortexA53;

/// <summary>What there is to know of a linked ELF64 file: where its code is, and its symbols. A file that does not hold together is an <see cref="InvalidDataException"/>.</summary>
internal static class ElfFile
{
    private const uint SegmentLoad = 1;
    private const uint SegmentExecutable = 1;
    private const uint SectionSymbols = 2;
    private const ulong SectionLoaded = 2;
    private const int SymbolBytes = 24;
    private const int TypeFunction = 2;

    internal readonly record struct Range(ulong Address, int Offset, int Bytes);

    private readonly record struct NamedAddress(ulong Address, string Name, bool IsFunction);

    /// <summary>
    /// The executable segments less the data in them, which the assembler marks with <c>$d</c> up to the next <c>$x</c> (AArch64 ELF psABI, "Mapping
    /// symbols"). The .NET compiler marks nothing and puts no data among its code: so a function ends data too.
    /// </summary>
    public static List<Range> Code(ReadOnlySpan<byte> image)
    {
        var symbols = Symbols(image);
        var code = new List<Range>();
        foreach (var segment in ExecutableSegments(image))
        {
            var start = segment.Address;
            var isData = false;
            foreach (var symbol in symbols)
            {
                if (symbol.Address < segment.Address || symbol.Address >= segment.Address + (ulong)segment.Bytes)
                    continue;
                if (!isData && IsMark(symbol.Name, 'd'))
                {
                    Add(code, segment, start, symbol.Address);
                    isData = true;
                }
                else if (isData && (symbol.IsFunction || IsMark(symbol.Name, 'x')))
                {
                    start = symbol.Address;
                    isData = false;
                }
            }

            if (!isData)
                Add(code, segment, start, segment.Address + (ulong)segment.Bytes);
        }

        return code;
    }

    public static ulong Symbol(ReadOnlySpan<byte> image, string name)
    {
        foreach (var symbol in Symbols(image))
        {
            if (symbol.Name == name)
                return symbol.Address;
        }

        throw new InvalidDataException($"no symbol {name}");
    }

    public static int FileOffset(ReadOnlySpan<byte> image, ulong address)
    {
        foreach (var segment in ExecutableSegments(image))
        {
            if (address >= segment.Address && address < segment.Address + (ulong)segment.Bytes)
                return segment.Offset + (int)(address - segment.Address);
        }

        throw new InvalidDataException($"0x{address:x} is in no executable segment");
    }

    private static void Add(List<Range> code, Range segment, ulong start, ulong end)
    {
        // Whole instructions.
        start = (start + 3) & ~3UL;
        if (end > start)
            code.Add(new Range(start, segment.Offset + (int)(start - segment.Address), (int)(end - start) & ~3));
    }

    // "$d", or "$d." and anything.
    private static bool IsMark(string name, char kind) => name.Length >= 2 && name[0] == '$' && name[1] == kind && (name.Length == 2 || name[2] == '.');

    private static List<Range> ExecutableSegments(ReadOnlySpan<byte> image)
    {
        if (image.Length < 64 || BinaryPrimitives.ReadUInt32BigEndian(image) != 0x7F45_4C46 || image[4] != 2 || image[5] != 1)
            throw new InvalidDataException("not a little-endian ELF64 file");
        var headers = Int(image, 32);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(image[56..]);
        var segments = new List<Range>();
        for (var i = 0; i < count; i++)
        {
            var header = Slice(image, headers + i * 56, 56);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != SegmentLoad || (BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) & SegmentExecutable) == 0)
                continue;
            var segment = new Range(BinaryPrimitives.ReadUInt64LittleEndian(header[16..]), Int(header, 8), Int(header, 32));
            _ = Slice(image, segment.Offset, segment.Bytes);
            segments.Add(segment);
        }

        return segments;
    }

    // By address. At one address, functions and marks of code come last: they end the data before them.
    private static List<NamedAddress> Symbols(ReadOnlySpan<byte> image)
    {
        var headers = Int(image, 40);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(image[60..]);
        for (var i = 0; i < count; i++)
        {
            var header = Slice(image, headers + i * 64, 64);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) != SectionSymbols)
                continue;
            var names = Slice(image, headers + BinaryPrimitives.ReadInt32LittleEndian(header[40..]) * 64, 64);
            var text = Slice(image, Int(names, 24), Int(names, 32));
            var table = Slice(image, Int(header, 24), Int(header, 32));
            var symbols = new List<NamedAddress>(table.Length / SymbolBytes);
            for (var at = 0; at + SymbolBytes <= table.Length; at += SymbolBytes)
            {
                // Debugging information begins at address 0 and has marks, too, which say nothing about the code at the same address (#246).
                int section = BinaryPrimitives.ReadUInt16LittleEndian(table[(at + 6)..]);
                if (section < count && section != 0 && (BinaryPrimitives.ReadUInt64LittleEndian(Slice(image, headers + section * 64, 64)[8..]) & SectionLoaded) == 0)
                    continue;
                var name = text[BinaryPrimitives.ReadInt32LittleEndian(table[at..])..];
                symbols.Add(new NamedAddress(
                    BinaryPrimitives.ReadUInt64LittleEndian(table[(at + 8)..]), Encoding.UTF8.GetString(name[..name.IndexOf((byte)0)]), (table[at + 4] & 0xF) == TypeFunction));
            }

            return [.. symbols.OrderBy(symbol => symbol.Address).ThenBy(symbol => symbol.IsFunction || IsMark(symbol.Name, 'x') ? 1 : 0)];
        }

        throw new InvalidDataException("no symbols");
    }

    private static int Int(ReadOnlySpan<byte> from, int at)
    {
        var value = BinaryPrimitives.ReadUInt64LittleEndian(from[at..]);
        return value <= int.MaxValue ? (int)value : throw new InvalidDataException("a file of this size is not one of ours");
    }

    private static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> image, int offset, int bytes) =>
        offset >= 0 && bytes >= 0 && offset <= image.Length - bytes ? image.Slice(offset, bytes) : throw new InvalidDataException("the file ends too early");
}
