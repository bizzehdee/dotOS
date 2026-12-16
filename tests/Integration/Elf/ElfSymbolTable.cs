using System.Buffers.Binary;
using System.Text;

namespace DotKernel.Tests.Integration.Elf;

/// <summary>The symbol names of a 64-bit little-endian ELF file's .symtab, read without any external tool.</summary>
public static class ElfSymbolTable
{
    private const int SectionHeaderOffsetField = 0x28;
    private const int SectionHeaderEntrySizeField = 0x3A;
    private const int SectionHeaderCountField = 0x3C;
    private const int SectionHeaderSize64 = 64;
    private const uint SectionTypeSymbolTable = 2;
    private const int SymbolSize64 = 24;
    private const ushort SectionIndexUndefined = 0;

    /// <summary>The names the file leaves undefined for the linker to resolve.</summary>
    public static IReadOnlySet<string> ReadUndefinedNames(string path) => ReadNames(path, defined: false);

    /// <summary>The names the file defines.</summary>
    public static IReadOnlySet<string> ReadDefinedNames(string path) => ReadNames(path, defined: true);

    private static HashSet<string> ReadNames(string path, bool defined)
    {
        var header = ElfHeader.Read(path);
        if (header.Class != ElfHeader.Class64)
            throw new InvalidDataException($"'{path}' is not a 64-bit ELF file.");

        // Spans over the file bound every read, so a malformed offset throws rather than reads past the end.
        ReadOnlySpan<byte> file = File.ReadAllBytes(path);
        var sectionHeaders = checked((int)BinaryPrimitives.ReadUInt64LittleEndian(file[SectionHeaderOffsetField..]));
        var entrySize = BinaryPrimitives.ReadUInt16LittleEndian(file[SectionHeaderEntrySizeField..]);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(file[SectionHeaderCountField..]);
        if (entrySize != SectionHeaderSize64)
            throw new InvalidDataException($"'{path}' has {entrySize}-byte section headers; expected {SectionHeaderSize64}.");

        for (var index = 0; index < count; index++)
        {
            var section = file.Slice(sectionHeaders + index * entrySize, entrySize);
            if (BinaryPrimitives.ReadUInt32LittleEndian(section[4..]) != SectionTypeSymbolTable)
                continue;

            var stringTable = SectionContents(file, sectionHeaders, entrySize,
                (int)BinaryPrimitives.ReadUInt32LittleEndian(section[40..]));
            return Names(SectionContents(file, sectionHeaders, entrySize, index), stringTable, defined);
        }

        throw new InvalidDataException($"'{path}' has no symbol table.");
    }

    private static ReadOnlySpan<byte> SectionContents(ReadOnlySpan<byte> file, int sectionHeaders, int entrySize, int index)
    {
        var section = file.Slice(sectionHeaders + index * entrySize, entrySize);
        var offset = checked((int)BinaryPrimitives.ReadUInt64LittleEndian(section[24..]));
        var size = checked((int)BinaryPrimitives.ReadUInt64LittleEndian(section[32..]));
        return file.Slice(offset, size);
    }

    private static HashSet<string> Names(ReadOnlySpan<byte> symbols, ReadOnlySpan<byte> strings, bool defined)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        // Symbol 0 is the reserved null symbol.
        for (var offset = SymbolSize64; offset + SymbolSize64 <= symbols.Length; offset += SymbolSize64)
        {
            var symbol = symbols.Slice(offset, SymbolSize64);
            if ((BinaryPrimitives.ReadUInt16LittleEndian(symbol[6..]) != SectionIndexUndefined) != defined)
                continue;

            var name = strings[(int)BinaryPrimitives.ReadUInt32LittleEndian(symbol)..];
            var terminator = name.IndexOf((byte)0);
            if (terminator < 0)
                throw new InvalidDataException("A symbol name is not terminated.");
            if (terminator > 0)
                names.Add(Encoding.ASCII.GetString(name[..terminator]));
        }

        return names;
    }
}
