using System.Buffers.Binary;

namespace DotKernel.Tests.Integration.Elf;

/// <summary>The fields of an ELF file header that the tests check, read without any external tool.</summary>
public sealed record ElfHeader(byte Class, byte Data, ushort Type, ushort Machine)
{
    public const byte Class64 = 2;
    public const byte LittleEndian = 1;
    public const ushort TypeRelocatable = 1;
    public const ushort TypeExecutable = 2;
    public const ushort MachineX86_64 = 62;
    public const ushort MachineAArch64 = 183;

    private const int IdentSize = 16;
    private const int HeaderSize64 = 64;

    public static ElfHeader Read(string path)
    {
        var bytes = new byte[HeaderSize64];
        using (var stream = File.OpenRead(path))
        {
            stream.ReadExactly(bytes);
        }

        if (bytes[0] != 0x7F || bytes[1] != (byte)'E' || bytes[2] != (byte)'L' || bytes[3] != (byte)'F')
            throw new InvalidDataException($"'{path}' is not an ELF file.");

        if (bytes[5] != LittleEndian)
            throw new InvalidDataException($"'{path}' is not little-endian.");

        var type = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(IdentSize));
        var machine = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(IdentSize + 2));
        return new ElfHeader(bytes[4], bytes[5], type, machine);
    }
}
