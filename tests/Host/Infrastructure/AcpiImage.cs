using System.Text;
using DotKernel.Hal.Acpi;

namespace DotKernel.Tests.Host.Infrastructure;

/// <summary>
/// Pretend physical memory holding ACPI tables, as the kernel sees it through the direct map: tables are
/// placed at offsets in a buffer that stands for physical addresses from <see cref="PhysicalBase"/>.
/// </summary>
internal sealed unsafe class AcpiImage : IDisposable
{
    public const ulong PhysicalBase = 0x7FE0_0000;

    private readonly NativeBuffer _memory;
    private readonly NativeBuffer _ranges = new(4 * sizeof(ulong));
    private int _next;

    public AcpiImage(int size = 0x4000)
    {
        _memory = new NativeBuffer(size);
        Range = (PhysicalBase, (ulong)size);
    }

    /// <summary>The one range the window allows; a test may narrow it.</summary>
    public (ulong Base, ulong Length) Range { get; set; }

    public PhysicalWindow Window
    {
        get
        {
            _ranges.WriteU64(0, Range.Base);
            _ranges.WriteU64(8, Range.Length);
            return new PhysicalWindow(_memory.Address - PhysicalBase, (ulong*)_ranges.Pointer, 1);
        }
    }

    /// <summary>Copies <paramref name="bytes"/> in at the next 16-byte boundary and returns its physical address.</summary>
    public ulong Place(byte[] bytes)
    {
        var offset = _next;
        new Span<byte>(bytes).CopyTo(new Span<byte>(_memory.Pointer + offset, _memory.Size - offset));
        _next = (offset + bytes.Length + 15) & ~15;
        return PhysicalBase + (ulong)offset;
    }

    public byte* At(ulong physical) => _memory.Pointer + (physical - PhysicalBase);

    /// <summary>A table: the 36-byte header (checksum fixed up unless <paramref name="breakChecksum"/>), then <paramref name="body"/>.</summary>
    public static byte[] Table(string signature, byte[] body, byte revision = 1, bool breakChecksum = false)
    {
        var length = (uint)(AcpiTables.HeaderLength + body.Length);
        var bytes = new ByteWriter()
            .Bytes(Encoding.ASCII.GetBytes(signature)).U32(length).U8(revision).U8(0)
            .Bytes(Encoding.ASCII.GetBytes("DOTKRN")).Bytes(Encoding.ASCII.GetBytes("TESTTABL"))
            .U32(1).U32(0x4B54_4F44).U32(1)
            .Bytes(body)
            .ToArray();
        FixChecksum(bytes, 9, bytes.Length, breakChecksum);
        return bytes;
    }

    public static byte[] Xsdt(params ulong[] tables)
    {
        var body = new ByteWriter();
        foreach (var table in tables)
            body.U64(table);
        return Table("XSDT", body.ToArray());
    }

    public static byte[] Rsdt(params uint[] tables)
    {
        var body = new ByteWriter();
        foreach (var table in tables)
            body.U32(table);
        return Table("RSDT", body.ToArray());
    }

    /// <summary>An RSDP: revision 0 has the 20-byte layout; 2 adds the length, XSDT address and extended checksum.</summary>
    public static byte[] Rsdp(byte revision, uint rsdt, ulong xsdt = 0, bool breakChecksum = false)
    {
        var writer = new ByteWriter()
            .Bytes(Encoding.ASCII.GetBytes("RSD PTR ")).U8(0).Bytes(Encoding.ASCII.GetBytes("DOTKRN")).U8(revision).U32(rsdt);
        if (revision >= 2)
            writer.U32(36).U64(xsdt).U8(0).Zeros(3);
        var bytes = writer.ToArray();
        FixChecksum(bytes, 8, 20, breakChecksum);
        if (revision >= 2)
            FixChecksum(bytes, 32, 36, breakChecksum: false);
        return bytes;
    }

    public void Dispose()
    {
        _memory.Dispose();
        _ranges.Dispose();
    }

    private static void FixChecksum(byte[] bytes, int checksumOffset, int length, bool breakChecksum)
    {
        bytes[checksumOffset] = 0;
        byte sum = 0;
        for (var i = 0; i < length; i++)
            sum += bytes[i];
        bytes[checksumOffset] = (byte)(-sum + (breakChecksum ? 1 : 0));
    }
}
