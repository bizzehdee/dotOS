using System.Buffers.Binary;

namespace DotOS.Tools.Dk;

/// <summary>A program's ELF file, as far as <c>dk debug</c> has to know it (#197): for which architecture, and its code to compare with what runs.</summary>
public sealed class ProgramFile
{
    private const int HeaderBytes = 64;
    private const int SegmentHeaderBytes = 56;
    private const uint Load = 1;
    private const uint Executable = 1;
    private const uint Note = 4;
    private const int NoteHeaderBytes = 12;
    private const uint BuildType = 3;
    private const int BuildBytes = 8;
    private const int BeginningBytes = 64 * 1024;
    private readonly byte[] _file;
    private readonly int _codeAt;
    private readonly int _codeBytes;
    private readonly ulong _codeAddress;

    private ProgramFile(byte[] file, string architecture, int codeAt, int codeBytes, ulong codeAddress)
    {
        _file = file;
        Architecture = architecture;
        _codeAt = codeAt;
        _codeBytes = codeBytes;
        _codeAddress = codeAddress;
    }

    /// <summary>x64, arm64 or riscv64.</summary>
    public string Architecture { get; }

    /// <summary>Null for anything but a 64-bit ELF program of one of the three.</summary>
    public static ProgramFile? Parse(byte[] file)
    {
        if (file.Length < HeaderBytes || !file.AsSpan(0, 6).SequenceEqual("\u007fELF\u0002\u0001"u8))
            return null;
        var architecture = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(18)) switch { 62 => "x64", 183 => "arm64", 243 => "riscv64", _ => null };
        var at = BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(32));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(56));
        if (architecture == null || BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(54)) != SegmentHeaderBytes || at > (ulong)(file.Length - SegmentHeaderBytes))
            return null;
        for (var i = 0; i < count && at + (ulong)(i + 1) * SegmentHeaderBytes <= (ulong)file.Length; i++)
        {
            var header = file.AsSpan((int)at + i * SegmentHeaderBytes, SegmentHeaderBytes);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != Load || (BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) & Executable) == 0)
                continue;
            var offset = BinaryPrimitives.ReadUInt64LittleEndian(header[8..]);
            var bytes = BinaryPrimitives.ReadUInt64LittleEndian(header[32..]);
            if (bytes == 0 || offset > (ulong)file.Length || bytes > (ulong)file.Length - offset)
                return null;
            return new ProgramFile(file, architecture, (int)offset, (int)bytes, BinaryPrimitives.ReadUInt64LittleEndian(header[16..]));
        }

        return null;
    }

    /// <summary>
    /// The build that a crash report gives (#206): the hash which <c>ld.lld --build-id=fast</c> puts in a note near the file's beginning. Null when it has none, or is
    /// no program.
    /// </summary>
    public static string? BuildOf(string path)
    {
        using var file = File.OpenRead(path);
        var beginning = new byte[Math.Min(BeginningBytes, file.Length)];
        file.ReadExactly(beginning);
        return BuildOf(beginning);
    }

    public static string? BuildOf(ReadOnlySpan<byte> beginning)
    {
        if (beginning.Length < HeaderBytes || !beginning[..6].SequenceEqual("\u007fELF\u0002\u0001"u8))
            return null;
        var at = BinaryPrimitives.ReadUInt64LittleEndian(beginning[32..]);
        for (var i = BinaryPrimitives.ReadUInt16LittleEndian(beginning[56..]); i > 0 && at <= (ulong)(beginning.Length - SegmentHeaderBytes); i--, at += SegmentHeaderBytes)
        {
            var header = beginning.Slice((int)at, SegmentHeaderBytes);
            var offset = BinaryPrimitives.ReadUInt64LittleEndian(header[8..]);
            var bytes = BinaryPrimitives.ReadUInt64LittleEndian(header[32..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) == Note && offset <= (ulong)beginning.Length && bytes <= (ulong)beginning.Length - offset
                && BuildIn(beginning.Slice((int)offset, (int)bytes)) is { } build)
                return build;
        }

        return null;
    }

    // Each note: the sizes of its owner's name and of what it holds, its type, and both of them, filled up to 4 bytes.
    private static string? BuildIn(ReadOnlySpan<byte> notes)
    {
        while (notes.Length >= NoteHeaderBytes)
        {
            var owner = (BinaryPrimitives.ReadUInt32LittleEndian(notes) + 3UL) & ~3UL;
            var held = BinaryPrimitives.ReadUInt32LittleEndian(notes[4..]);
            var all = NoteHeaderBytes + owner + ((held + 3UL) & ~3UL);
            if (all > (ulong)notes.Length)
                return null;
            if (held == BuildBytes && BinaryPrimitives.ReadUInt32LittleEndian(notes[8..]) == BuildType && notes.Slice(NoteHeaderBytes, (int)owner).SequenceEqual("GNU\0"u8))
                return Convert.ToHexStringLower(notes.Slice(NoteHeaderBytes + (int)owner, BuildBytes));
            notes = notes[(int)all..];
        }

        return null;
    }

    /// <summary>
    /// <paramref name="count"/> pieces of its code, spread over all of it, with their addresses before the program is loaded anywhere. Two builds that differ
    /// in a method differ in much that comes after it.
    /// </summary>
    public IEnumerable<(ulong Address, byte[] Code)> Samples(int count, int bytes)
    {
        bytes = Math.Min(bytes, _codeBytes);
        for (var i = 0; i < count; i++)
        {
            var at = (int)((long)(_codeBytes - bytes) * i / Math.Max(1, count - 1));
            yield return (_codeAddress + (ulong)at, _file.AsSpan(_codeAt + at, bytes).ToArray());
        }
    }
}
