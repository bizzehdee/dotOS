using System.Buffers.Binary;

namespace DotKernel.Tests.Host.Infrastructure;

/// <summary>
/// A minimal static position-independent ELF64 executable of the shape build/build.sh links, for the loader's parser
/// (#30): a read-only page holding the headers, a code page with the entry point, and a data page holding the dynamic
/// section, RELATIVE relocations, a TLS template and the relocation targets, with RELRO over its start. Tests patch the
/// bytes <see cref="Build"/> returns, using the offsets here.
/// </summary>
public sealed class PieImageBuilder
{
    public const int HeaderBytes = 64;
    public const int ProgramHeaderBytes = 56;
    public const ulong CodeAddress = 0x1000;
    public const ulong DataAddress = 0x2000;
    public const ulong DynamicAddress = DataAddress;
    public const ulong RelaAddress = DataAddress + 0x100;
    public const ulong TlsAddress = DataAddress + 0x400;
    public const ulong TargetAddress = DataAddress + 0x800;
    public const int FileBytes = 0x3000;

    // Program header indexes, in Build's order.
    public const int LoadHeaders = 0;
    public const int LoadCode = 1;
    public const int LoadData = 2;
    public const int Dynamic = 3;
    public const int Tls = 4;
    public const int Relro = 5;
    public const int Stack = 6;
    public const int ProgramHeaderCount = 7;

    public ushort Machine { get; set; } = 62;
    public uint Flags { get; set; }
    public uint RelativeType { get; set; } = 8;
    public int Relocations { get; set; } = 3;

    public static int ProgramHeader(int index) => HeaderBytes + index * ProgramHeaderBytes;

    public byte[] Build()
    {
        var file = new byte[FileBytes];
        var span = file.AsSpan();
        file[0] = 0x7F;
        file[1] = (byte)'E';
        file[2] = (byte)'L';
        file[3] = (byte)'F';
        file[4] = 2;    // ELFCLASS64
        file[5] = 1;    // little-endian
        file[6] = 1;    // EV_CURRENT
        BinaryPrimitives.WriteUInt16LittleEndian(span[16..], 3);    // ET_DYN
        BinaryPrimitives.WriteUInt16LittleEndian(span[18..], Machine);
        BinaryPrimitives.WriteUInt32LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteUInt64LittleEndian(span[24..], CodeAddress);         // entry
        BinaryPrimitives.WriteUInt64LittleEndian(span[32..], HeaderBytes);         // program headers
        BinaryPrimitives.WriteUInt32LittleEndian(span[48..], Flags);
        BinaryPrimitives.WriteUInt16LittleEndian(span[52..], HeaderBytes);
        BinaryPrimitives.WriteUInt16LittleEndian(span[54..], ProgramHeaderBytes);
        BinaryPrimitives.WriteUInt16LittleEndian(span[56..], ProgramHeaderCount);

        var headersEnd = (ulong)(HeaderBytes + ProgramHeaderCount * ProgramHeaderBytes);
        WriteProgramHeader(span, LoadHeaders, 1, 4, 0, 0, headersEnd, headersEnd, 0x1000);
        WriteProgramHeader(span, LoadCode, 1, 5, CodeAddress, CodeAddress, 0x100, 0x100, 0x1000);
        WriteProgramHeader(span, LoadData, 1, 6, DataAddress, DataAddress, 0x900, 0x1000, 0x1000);
        WriteProgramHeader(span, Dynamic, 2, 6, DynamicAddress, DynamicAddress, 6 * 16, 6 * 16, 8);
        WriteProgramHeader(span, Tls, 7, 4, TlsAddress, TlsAddress, 16, 64, 16);
        WriteProgramHeader(span, Relro, 0x6474_E552, 4, DataAddress, DataAddress, 0x400, 0x400, 1);
        WriteProgramHeader(span, Stack, 0x6474_E551, 6, 0, 0, 0, 0, 16);

        // Dynamic section: RELA, RELASZ, RELAENT, RELACOUNT, FLAGS_1 (PIE), NULL.
        var dynamic = (int)DynamicAddress;
        WriteDynamic(span, dynamic, 0, 7, RelaAddress);
        WriteDynamic(span, dynamic, 1, 8, (ulong)(Relocations * 24));
        WriteDynamic(span, dynamic, 2, 9, 24);
        WriteDynamic(span, dynamic, 3, 0x6FFF_FFF9, (ulong)Relocations);
        WriteDynamic(span, dynamic, 4, 0x6FFF_FFFB, 0x0800_0000);
        WriteDynamic(span, dynamic, 5, 0, 0);

        for (var i = 0; i < Relocations; i++)
            WriteRelocation(span, i, TargetAddress + (ulong)i * 8, RelativeType, CodeAddress + (ulong)i);
        return file;
    }

    public static void WriteProgramHeader(Span<byte> file, int index, uint type, uint flags, ulong offset, ulong address, ulong fileBytes, ulong memoryBytes, ulong align)
    {
        var header = file[ProgramHeader(index)..];
        BinaryPrimitives.WriteUInt32LittleEndian(header, type);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], flags);
        BinaryPrimitives.WriteUInt64LittleEndian(header[8..], offset);
        BinaryPrimitives.WriteUInt64LittleEndian(header[16..], address);
        BinaryPrimitives.WriteUInt64LittleEndian(header[24..], address);
        BinaryPrimitives.WriteUInt64LittleEndian(header[32..], fileBytes);
        BinaryPrimitives.WriteUInt64LittleEndian(header[40..], memoryBytes);
        BinaryPrimitives.WriteUInt64LittleEndian(header[48..], align);
    }

    public static void WriteDynamic(Span<byte> file, int dynamic, int index, long tag, ulong value)
    {
        BinaryPrimitives.WriteInt64LittleEndian(file[(dynamic + index * 16)..], tag);
        BinaryPrimitives.WriteUInt64LittleEndian(file[(dynamic + index * 16 + 8)..], value);
    }

    public static void WriteRelocation(Span<byte> file, int index, ulong offset, ulong info, ulong addend)
    {
        var entry = file[((int)RelaAddress + index * 24)..];
        BinaryPrimitives.WriteUInt64LittleEndian(entry, offset);
        BinaryPrimitives.WriteUInt64LittleEndian(entry[8..], info);
        BinaryPrimitives.WriteUInt64LittleEndian(entry[16..], addend);
    }
}
