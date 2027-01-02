using System.Buffers.Binary;

namespace DotOS.Tools.Dk;

/// <summary>A program's ELF file, as far as <c>dk debug</c> has to know it (#197): for which architecture, and its code to compare with what runs.</summary>
public sealed class ProgramFile
{
    private const int HeaderBytes = 64;
    private const int SegmentHeaderBytes = 56;
    private const uint Load = 1;
    private const uint Executable = 1;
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
