using System.Buffers.Binary;
using DotKernel.Hal.Acpi;
using DotKernel.Hal.Arm64;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>Arm's IOMMU (#73): the ACPI table that says which stream a device is, and the words it reads, with the specification's bit positions.</summary>
public sealed unsafe class SmmuTests
{
    private const int Its = 48;
    private const int Smmu = Its + 24;
    private const int SmmuBytes = 68 + 20;

    // An ITS group, an SMMU, and a root complex whose first 256 devices are behind the SMMU and the others are not.
    private static byte[] Table(uint segment = 0) => Join(
        Node(0, 24, []),
        SmmuNode(0x0905_0000, 106, isCoherent: true),
        RootComplex(segment, Map(0, 256, 0x100, Smmu), Map(0x100, 0xFF00, 0x100, Its)),
        Reserved([(0x9000_0000, 0x1_0000), (0xA000_0000, 0x2_0000)], Map(0, 2, 0x108, Smmu), Map(0, 1, 0x7000, Smmu)));

    [Fact]
    public void ADeviceIsAStreamOfItsSmmu() => Read(Table(), (in Iort iort) =>
    {
        Assert.True(iort.TryGetSmmu(0, out var node, out var registers, out var line, out var isCoherent));
        Assert.Equal(((uint)Smmu, 0x0905_0000UL, 106u, true), (node, registers, line, isCoherent));
        Assert.False(iort.TryGetSmmu(1, out _, out _, out _, out _));
        Assert.True(iort.TryFindStream(0x08, node, out var stream));
        Assert.Equal(0x108u, stream);
        Assert.True(iort.TryFindStream(0xFF, node, out _));
        Assert.False(iort.TryFindStream(0x100, node, out _));
        Assert.True(iort.TryFindRequester(0x1FF, node, out var requester));
        Assert.Equal(0xFFu, requester);
        Assert.False(iort.TryFindRequester(0xFF, node, out _));
    });

    [Fact]
    public void AnotherSegmentsDevicesAreNotOurs() =>
        Read(Table(segment: 1), (in Iort iort) => Assert.False(iort.TryFindStream(0x08, Smmu, out _)));

    [Fact]
    public void ReservedMemoryIsForEachOfItsDevices() => Read(Table(), (in Iort iort) =>
    {
        var found = new List<(uint, ulong, ulong)>();
        for (var i = 0; iort.TryGetReservation(i, out var requester, out var first, out var last); i++)
            found.Add(last < first ? (0, 0, 0) : (requester, first, last));
        Assert.Equal([
            (0x08, 0x9000_0000, 0x9000_FFFF), (0x09, 0x9000_0000, 0x9000_FFFF), (0, 0, 0),
            (0x08, 0xA000_0000, 0xA001_FFFF), (0x09, 0xA000_0000, 0xA001_FFFF), (0, 0, 0)], found);
    });

    [Fact]
    public void ADamagedTableIsRefusedWhole()
    {
        var whole = Table();
        Assert.True(IsRead(whole));
        for (var length = 36; length < whole.Length; length++)
            Assert.False(IsRead(whole[..length]));
        foreach (var (at, value) in new (int, uint)[]
        {
            (36, 5), (40, 0xFFFF_FFFF), (40, 49), (Smmu + 8, 2), (Smmu + 12, 0), (Smmu + 12, 0xFFFF_FFF0), (Smmu + SmmuBytes + 8, 0x1000_0000),
            (whole.Length - 80 - 28 + 20, 100), (whole.Length - 80 - 28 + 24, 0xFFFF_FFFF),
        })
        {
            var damaged = (byte[])whole.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(damaged.AsSpan(at), value);
            Assert.False(IsRead(damaged), $"{value:x} at {at}");
        }
    }

    [Fact]
    public void ATableOfAnyBytesIsReadToAnEnd()
    {
        var random = new Random(73);
        for (var round = 0; round < 20_000; round++)
        {
            var bytes = Table();
            for (var i = 0; i < 3; i++)
                bytes[random.Next(36, bytes.Length)] = (byte)random.Next(256);
            using var table = new NativeBuffer(bytes.Length);
            table.Write(bytes);
            if (!Iort.TryRead(table.Pointer, (uint)bytes.Length, out var iort))
                continue;
            for (var i = 0; i < 8; i++)
                iort.TryGetReservation(i, out _, out _, out _);
            iort.TryFindStream((uint)random.Next(0x1_0000), Smmu, out _);
            iort.TryGetSmmu(0, out _, out _, out _, out _);
        }
    }

    [Fact]
    public void EntriesAndCommandsHaveTheirBits()
    {
        Assert.Equal(0x8123_4009UL, SmmuFormat.StreamTable(0x8123_4000, 9));
        Assert.Equal(0x8123_4000UL, SmmuFormat.StreamTableAddress(0x8123_4009));
        Assert.Equal(0x8123_404BUL, SmmuFormat.Stream(0x8123_4040));                    // V, Config 0b101
        Assert.Equal(0x0000_1000_0000_00D4UL, SmmuFormat.StreamAttributes(true, true));
        Assert.Equal(0UL, SmmuFormat.StreamAttributes(false, false));
        Assert.Equal(0x000A_E205_C000_3510UL, SmmuFormat.Context(0xA, 5, true));        // T0SZ 16, EPD1, V, IPS, AA64, R, A, ASET, ASID
        Assert.Equal(0x000A_E205_C000_0010UL, SmmuFormat.Context(0xA, 5, false));
        Assert.Equal(0x0000_0108_0000_0003UL, SmmuFormat.InvalidateStream(0x108));
        Assert.Equal(0x000A_0000_0000_0011UL, SmmuFormat.InvalidateSpace(0xA));
        Assert.Equal((0x04UL, 31UL, 0x30UL, 0x46UL), (SmmuFormat.InvalidateAllStreams, SmmuFormat.AllStreams, SmmuFormat.InvalidateAllSpaces, SmmuFormat.Sync));
        Assert.Equal((32, 40, 48, 48), (SmmuFormat.AddressBits(0), SmmuFormat.AddressBits(2), SmmuFormat.AddressBits(5), SmmuFormat.AddressBits(6)));
    }

    [Theory]
    [InlineData(0x10, 0, true, true, true)]
    [InlineData(0x10, 1UL << 35, true, false, true)]
    [InlineData(0x02, 0, true, false, false)]           // a stream without an entry
    [InlineData(0x24, 0, false, false, false)]          // a page request
    [InlineData(0x00, 0, false, false, false)]
    public void AnEventSaysWhichStreamDidWhat(uint type, ulong second, bool isFault, bool isWrite, bool hasAddress)
    {
        Assert.Equal(isFault, SmmuFormat.TryReadEvent((0x108UL << 32) | type, second, out var stream, out var read, out var wrote, out var address));
        Assert.Equal((0x108u, type, isWrite, hasAddress), (stream, read, wrote, address));
    }

    private delegate void Check(in Iort iort);

    private static void Read(byte[] table, Check check)
    {
        fixed (byte* at = table)
        {
            Assert.True(Iort.TryRead(at, (uint)table.Length, out var iort));
            check(iort);
        }
    }

    private static bool IsRead(byte[] table)
    {
        fixed (byte* at = table)
            return Iort.TryRead(at, (uint)table.Length, out _);
    }

    private static byte[] Join(params byte[][] nodes)
    {
        byte[] bytes = [.. new byte[48], .. nodes.SelectMany(node => node)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(36), (uint)nodes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(40), 48);
        return bytes;
    }

    private static byte[] Node(byte type, int header, byte[][] maps)
    {
        byte[] bytes = [.. new byte[header], .. maps.SelectMany(map => map)];
        bytes[0] = type;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(1), (ushort)bytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), (uint)maps.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), (uint)(maps.Length == 0 ? 0 : header));
        return bytes;
    }

    private static byte[] SmmuNode(ulong registers, uint line, bool isCoherent)
    {
        var node = Node(4, 68, [Map(0, 0x1_0000, 0, Its)]);
        BinaryPrimitives.WriteUInt64LittleEndian(node.AsSpan(16), registers);
        node[24] = isCoherent ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt32LittleEndian(node.AsSpan(44), line);
        return node;
    }

    private static byte[] RootComplex(uint segment, params byte[][] maps)
    {
        var node = Node(2, 36, maps);
        BinaryPrimitives.WriteUInt32LittleEndian(node.AsSpan(28), segment);
        return node;
    }

    // The ranges come after the mappings.
    private static byte[] Reserved((ulong Base, ulong Bytes)[] ranges, params byte[][] maps)
    {
        var node = Node(6, 28, [.. maps, .. ranges.Select(range =>
        {
            var bytes = new byte[20];
            BinaryPrimitives.WriteUInt64LittleEndian(bytes, range.Base);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(8), range.Bytes);
            return bytes;
        })]);
        BinaryPrimitives.WriteUInt32LittleEndian(node.AsSpan(8), (uint)maps.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(node.AsSpan(20), (uint)ranges.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(node.AsSpan(24), (uint)(28 + 20 * maps.Length));
        return node;
    }

    private static byte[] Map(uint input, uint count, uint output, int reference)
    {
        var bytes = new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, input);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), count - 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), output);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), (uint)reference);
        return bytes;
    }
}
