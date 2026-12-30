using System.Buffers.Binary;
using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;
using DotKernel.Hal.X64;
using DotOS.Tests.Host.Infrastructure;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>AMD's IOMMU (#73): the ACPI table that says who is behind which, and the words it reads and writes, with the specification's bit positions.</summary>
[Collection(FramePoolCollection.Name)]
public sealed unsafe class AmdViTests : IDisposable
{
    private readonly FramePool _pool = new(32);

    public void Dispose() => _pool.Dispose();

    [Fact]
    public void ADeviceIsBehindTheUnitWhoseEntriesNameIt()
    {
        var table = Table(
            Unit(0x10, 0x0002, 0xFEB8_0000, 0, One(0x0010, 0), Range(0x0100, 0x01FF, 0), Special(0x00A0), One(0x00A0, 0x90)),
            Unit(0x10, 0x4002, 0xFEB9_0000, 0, Aliased(0x4100, 0x4000), AliasedRange(0x4200, 0x4207, 0x4000), Extended(0x4300), ExtendedRange(0x4400, 0x4410)),
            Unit(0x10, 0x8002, 0xFEBA_0000, 1, Everything(0)));
        Read(table, (in Ivrs ivrs) =>
        {
            foreach (var id in (uint[])[0x0010, 0x0100, 0x0180, 0x01FF, 0x00A0])
                Assert.True(ivrs.IsBehind(0, id, out _), $"{id:x}");
            foreach (var id in (uint[])[0x0011, 0x00FF, 0x0200, 0x1_0010, 0x4100])
                Assert.False(ivrs.IsBehind(0, id, out _), $"{id:x}");
            foreach (var id in (uint[])[0x4100, 0x4200, 0x4207, 0x4300, 0x4400, 0x4410])
                Assert.True(ivrs.IsBehind(1, id, out _), $"{id:x}");
            foreach (var id in (uint[])[0x4000, 0x4208, 0x4301, 0x4411])
                Assert.False(ivrs.IsBehind(1, id, out _), $"{id:x}");
            Assert.False(ivrs.IsBehind(2, 0x0010, out _));                  // another segment
            Assert.False(ivrs.IsBehind(3, 0x0010, out _));
            Assert.True(ivrs.IsBehind(0, 0x00A0, out var settings));
            Assert.Equal(0x90, settings);
        });
    }

    [Fact]
    public void AnEntryForAllCountsUnlessOneNamesTheDevice() =>
        Read(Table(Unit(0x11, 2, 0xFEB8_0000, 0, One(0x10, 0x20), Everything(0x10))), (in Ivrs ivrs) =>
        {
            Assert.True(ivrs.IsBehind(0, 0x10, out var settings));
            Assert.Equal(0x20, settings);
            Assert.True(ivrs.IsBehind(0, 0xFFFF, out settings));
            Assert.Equal(0x10, settings);
        });

    [Fact]
    public void OfSeveralBlocksForAUnitTheNewestCounts()
    {
        var table = Table(
            Unit(0x10, 0x0002, 0x1000, 0, One(0x10, 0)), Unit(0x10, 0x4002, 0x2000, 0, One(0x4010, 0)),
            Unit(0x11, 0x0002, 0x3000, 0, One(0x11, 0)), Unit(0x40, 0x0002, 0x5000, 0, One(0x12, 0), Named(0x13, "\\_SB.FUR0")));
        Read(table, (in Ivrs ivrs) =>
        {
            Assert.True(ivrs.TryGetUnit(0, out var registers, out var function, out var capability, out var flags));
            Assert.Equal((0x2000UL, 0x4002u, 0x64u, (byte)0x2B), (registers, function, capability, flags));
            Assert.True(ivrs.TryGetUnit(1, out registers, out function, out _, out _));
            Assert.Equal((0x5000UL, 2u), (registers, function));
            Assert.False(ivrs.TryGetUnit(2, out _, out _, out _, out _));
            Assert.True(ivrs.IsBehind(1, 0x12, out _));
            Assert.True(ivrs.IsBehind(1, 0x13, out _));
            Assert.False(ivrs.IsBehind(1, 0x11, out _));
        });
    }

    [Fact]
    public void ReservedMemoryIsForTheDevicesThatAreThere()
    {
        var table = Table(
            Unit(0x10, 2, 0x1000, 0, Everything(0)),
            Memory(0x21, 0x0010, 0, 7, 0x7C00_0000, 0x10_0000),
            Memory(0x22, 0x0100, 0x01FF, 7, 0x1000, 0x2000),        // of these only 01:00.0 and 01:00.3 are there
            Memory(0x20, 0, 0, 7, 0x5000, 0x1000),                  // all devices: none can be named
            Memory(0x22, 0, 0xFFFF, 7, 0x5000, 0x1000),             // too many
            Memory(0x21, 0x0018, 0, 0, 0x5000, 0x1000),             // to be kept from it: it is
            Memory(0x21, 0x0020, 0, 8, 0x6000, 0x1000),             // excluded from translation
            Memory(0x21, 0x0020, 0, 7, ulong.MaxValue - 10, 0x1000));
        Read(table, (in Ivrs ivrs) =>
        {
            (uint, ulong, ulong)[] expected =
            [
                (0x0010, 0x7C00_0000, 0x7C0F_FFFF), (0x0100, 0x1000, 0x2FFF), (0x0103, 0x1000, 0x2FFF), (0, 1, 0), (0, 1, 0), (0x0020, 0x6000, 0x6FFF), (0x0020, 1, 0),
            ];
            for (var i = 0; i < expected.Length; i++)
            {
                Assert.True(ivrs.TryGetReservation(i, out var device, out var first, out var last));
                Assert.Equal(expected[i], (device, first, last));
            }

            Assert.False(ivrs.TryGetReservation(expected.Length, out _, out _, out _));
        });
    }

    [Theory]
    [InlineData(0u, 48)]
    [InlineData(40u, 40)]
    [InlineData(32u, 32)]
    [InlineData(64u, 48)]
    public void AddressesAreAsWideAsTheTableSays(uint bits, int expected)
    {
        var table = Table(Unit(0x10, 2, 0x1000, 0, Everything(0)));
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(36), bits << 15);
        Read(table, (in Ivrs ivrs) => Assert.Equal(expected, ivrs.AddressBits));
    }

    [Fact]
    public void ADamagedTableIsRefusedWhole()
    {
        var whole = Table(Unit(0x40, 2, 0x1000, 0, One(0x10, 0), Named(0x13, "AB")), Memory(0x21, 0x10, 0, 7, 0x1000, 0x1000));
        Assert.True(IsRead(whole));
        var unit = 40 + 4 + 24;
        for (var length = 36; length < whole.Length; length++)
            Assert.Equal(length == 48 || length == 48 + unit, IsRead(whole[..length]));
        foreach (var (at, value) in new (int, byte)[] { (50, 0), (50, 3), (50, 255), (50, 41), (88, 200), (92 + 21, 3), (92 + 21, 1), (48 + unit + 2, 31) })
        {
            var damaged = (byte[])whole.Clone();
            damaged[at] = value;
            Assert.False(IsRead(damaged), $"byte {at} as {value}");
        }
    }

    [Fact]
    public void AnyBytesAreReadWithinTheTable()
    {
        var random = new Random(74);
        for (var round = 0; round < 20_000; round++)
        {
            var bytes = Table(
                Unit(0x40, 2, 0x1000, 0, One(0x10, 0), Range(0x20, 0x30, 0), Named(0x13, "AB")), Memory(0x22, 0x100, 0x110, 7, 0x1000, 0x1000));
            for (var i = 0; i < 3; i++)
                bytes[random.Next(48, bytes.Length)] = (byte)random.Next(256);
            using var guarded = new NativeBuffer(bytes.Length);
            bytes.CopyTo(new Span<byte>(guarded.Pointer, bytes.Length));
            if (!Ivrs.TryRead(guarded.Pointer, (uint)bytes.Length, &Configuration, out var ivrs))
                continue;
            for (var i = 0; i < 3; i++)
                ivrs.IsBehind(i, (uint)random.Next(0x1_0000), out _);
            for (var i = 0; i < 4; i++)
                ivrs.TryGetReservation(i, out _, out _, out _);
        }
    }

    [Fact]
    public void EntriesAndCommandsHaveTheirBits()
    {
        Assert.Equal(0x1UL, AmdViFormat.Refused);                                               // V 0, without TV 1
        Assert.Equal(0x6000_0001_2345_6803UL, AmdViFormat.Through(0x1_2345_6000));              // and Mode 11:9 of four levels
        Assert.Equal(0x0000_0000_0000_000AUL, AmdViFormat.Domain(0xA, 0xC7));                   // DomainID 79:64
        Assert.Equal(0x0000_0100_0000_000AUL, AmdViFormat.Domain(0xA, 0x10));                   // SysMgt 105:104
        Assert.Equal(0xAu, AmdViFormat.DomainOf(AmdViFormat.Domain(0xA, 0x30)));
        Assert.Equal(0x1000_0001_2345_6005UL, AmdViFormat.Wait(0x1_2345_6000));                 // figure 41
        Assert.Equal(0x2000_0000_0000_0108UL, AmdViFormat.InvalidateEntry(0x108));              // figure 42
        Assert.Equal(0x3000_000A_0000_0000UL, AmdViFormat.InvalidatePages(0xA));                // figure 43
        Assert.Equal(0x7FFF_FFFF_FFFF_F003UL, AmdViFormat.InvalidatePagesSecond);
        Assert.Equal(0x8000_0000_0000_0000UL, AmdViFormat.InvalidateAll);                       // figure 48
    }

    [Fact]
    public void AnEventSaysWhichDeviceDidWhat()
    {
        Assert.True(AmdViFormat.TryReadEvent(0x2030_000A_0000_0108, 0x1234_5678, out var fault));   // PR 20, RW 21
        Assert.Equal((0x108u, true, true, true, 0x1234_5678UL, 2u), (fault.RequesterId, fault.HasAddress, fault.HasDirection, fault.IsWrite, fault.Address, fault.Cause));
        Assert.True(AmdViFormat.TryReadEvent(0x2010_000A_0000_0108, 0x1234_5678, out fault));
        Assert.True(fault.HasDirection && !fault.IsWrite);
        Assert.True(AmdViFormat.TryReadEvent(0x2020_000A_0000_0108, 0x1234_5678, out fault));       // a page that is not there
        Assert.True(fault.HasAddress && !fault.HasDirection);
        Assert.True(AmdViFormat.TryReadEvent(0x1000_0000_0000_0108, 0x1234_5678, out fault));
        Assert.Equal((0x108u, false, 1u), (fault.RequesterId, fault.HasAddress, fault.Cause));
        foreach (var code in (ulong[])[0, 5, 6, 7, 9, 15])
            Assert.False(AmdViFormat.TryReadEvent(code << 60, 0, out _), $"{code}");
    }

    [Fact]
    public void TablesNameTheLevelBelowThem()
    {
        var memory = _pool.Memory;
        Assert.True(PageTableEditor<AmdViPageTableFormat>.TryCreateRoot(memory, out var root));
        const ulong page = 0x1234_5678_9000;
        Assert.Equal(MapResult.Mapped, IdentityTables<AmdViPageTableFormat>.Map(memory, root, new PhysAddr(page), 1UL << 48, null));
        var table = root.Value;
        for (var level = 3; level > 0; level--)
        {
            var entry = memory.Table(table)[(page >> (12 + 9 * level)) & 511];
            Assert.Equal((ulong)level, entry >> 9 & 7);
            Assert.Equal(0x6000_0000_0000_0001UL, entry & 0xFFF0_0000_0000_01FF);
            table = entry & 0x000F_FFFF_FFFF_F000;
        }

        Assert.Equal(page | 0x6000_0000_0000_0001UL, memory.Table(table)[(page >> 12) & 511]);
        Assert.Equal(MapResult.NotCanonical, IdentityTables<AmdViPageTableFormat>.Map(memory, root, new PhysAddr(1UL << 40), 1UL << 40, null));
        IdentityTables<AmdViPageTableFormat>.Destroy(memory, root);
        Assert.Equal(0, _pool.InUse);
    }

    private delegate void Check(in Ivrs ivrs);

    private static void Read(byte[] table, Check check)
    {
        fixed (byte* at = table)
        {
            Assert.True(Ivrs.TryRead(at, (uint)table.Length, &Configuration, out var ivrs));
            check(ivrs);
        }
    }

    private static bool IsRead(byte[] table)
    {
        fixed (byte* at = table)
            return Ivrs.TryRead(at, (uint)table.Length, &Configuration, out _);
    }

    private static uint Configuration(uint requesterId, uint offset) => requesterId is 0x0100 or 0x0103 && offset == 0 ? 0x1234_1022 : uint.MaxValue;

    private static byte[] Table(params byte[][] blocks) => [.. new byte[48], .. blocks.SelectMany(bytes => bytes)];

    private static byte[] Unit(byte type, ushort function, ulong registers, ushort segment, params byte[][] entries)
    {
        byte[] bytes = [.. new byte[type == 0x10 ? 24 : 40], .. entries.SelectMany(entry => entry)];
        bytes[0] = type;
        bytes[1] = 0x2B;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), (ushort)bytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), function);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), 0x64);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(8), registers);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(16), segment);
        return bytes;
    }

    private static byte[] Memory(byte type, ushort device, ushort last, byte flags, ulong start, ulong length)
    {
        var bytes = new byte[32];
        bytes[0] = type;
        bytes[1] = flags;
        bytes[2] = 32;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), device);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), last);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(16), start);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(24), length);
        return bytes;
    }

    private static byte[] Entry(byte type, ushort device, byte settings) => [type, (byte)device, (byte)(device >> 8), settings];

    private static byte[] Wide(byte type, ushort device, ushort other, byte settings) => [.. Entry(type, device, settings), 0, (byte)other, (byte)(other >> 8), 0];

    private static byte[] Everything(byte settings) => Entry(1, 0, settings);

    private static byte[] One(ushort device, byte settings) => Entry(2, device, settings);

    private static byte[] Range(ushort first, ushort last, byte settings) => [.. Entry(3, first, settings), .. Entry(4, last, 0)];

    private static byte[] Aliased(ushort device, ushort alias) => Wide(66, device, alias, 0);

    private static byte[] AliasedRange(ushort first, ushort last, ushort alias) => [.. Wide(67, first, alias, 0), .. Entry(4, last, 0)];

    private static byte[] Extended(ushort device) => Wide(70, device, 0, 0);

    private static byte[] ExtendedRange(ushort first, ushort last) => [.. Wide(71, first, 0, 0), .. Entry(4, last, 0)];

    private static byte[] Special(ushort device) => [72, 0, 0, 0xD7, 0, (byte)device, (byte)(device >> 8), 1];

    private static byte[] Named(ushort device, string id) =>
        [0xF0, (byte)device, (byte)(device >> 8), 0, .. "AMDI0020"u8, .. new byte[8], 2, (byte)id.Length, .. System.Text.Encoding.ASCII.GetBytes(id)];
}
