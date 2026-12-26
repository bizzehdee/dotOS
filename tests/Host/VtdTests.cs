using System.Buffers.Binary;
using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;
using DotKernel.Hal.X64;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>Intel's IOMMU (#73): the ACPI table that says who is behind which, and the words it reads, with the specification's bit positions.</summary>
[Collection(FramePoolCollection.Name)]
public sealed unsafe class VtdTests : IDisposable
{
    private const uint Bridge = 0x00E0;         // 00:1c.0, with buses 2 to 5 behind it
    private const uint InnerBridge = 0x0208;    // 02:01.0, with bus 3

    private static readonly List<ulong> s_cleaned = [];
    private readonly FramePool _pool = new(32);

    public void Dispose() => _pool.Dispose();

    [Fact]
    public void ADeviceIsBehindTheUnitThatNamesItOrTheOneThatTakesTheRest()
    {
        var table = Table(
            Unit(0xFED9_0000, false, 0, Scope(1, 0, 2, 0)),                     // 00:02.0
            Unit(0xFED9_1000, false, 0, Scope(2, 0, 0x1C, 0)),                  // a bridge and all behind it
            Unit(0xFED9_2000, false, 0, Scope(1, 0, 0x1C, 0, 1, 0, 4, 2)),      // named, but the bridge's unit comes first
            Unit(0xFED9_3000, false, 1, Scope(1, 0, 3, 0)),                     // another segment
            Unit(0xFED9_4000, true, 0, Scope(3, 0xF0, 0x1F, 0)));               // the rest, and an I/O APIC
        Read(table, (in Dmar dmar) =>
        {
            Assert.Equal(0, dmar.UnitOf(0x0010));
            Assert.Equal(1, dmar.UnitOf(Bridge));
            Assert.Equal(1, dmar.UnitOf(0x0200));
            Assert.Equal(1, dmar.UnitOf(0x05FF));
            Assert.Equal(4, dmar.UnitOf(0x0600));
            Assert.Equal(4, dmar.UnitOf(0x0018));
            Assert.Equal(4, dmar.UnitOf(0x0011));
            Assert.Equal(-1, dmar.UnitOf(0x1_0010));
            Assert.True(dmar.TryGetUnit(4, out var registers, out var bytes));
            Assert.Equal(0xFED9_4000UL, registers);
            Assert.Equal(4096UL, bytes);
            Assert.False(dmar.TryGetUnit(5, out _, out _));
        });
    }

    [Fact]
    public void WithoutAUnitForTheRestOtherDevicesAreBehindNone() =>
        Read(Table(Unit(0xFED9_0000, false, 0, Scope(1, 0, 2, 0))), (in Dmar dmar) => Assert.Equal(-1, dmar.UnitOf(0x0018)));

    [Fact]
    public void ReservedMemoryNamesItsDevicesThroughTheirBridges()
    {
        var table = Table(
            Unit(0xFED9_0000, true, 0),
            Reserved(0x7C00_0000, 0x7FFF_FFFF, 0, Scope(1, 0, 2, 0), Scope(1, 0, 0x1C, 0, 1, 0, 4, 2)),
            Reserved(0x1000, 0x1FFF, 1, Scope(1, 0, 2, 0)),
            Reserved(0x2000, 0x2FFF, 0, Scope(1, 0, 0x1D, 0, 0, 0)));       // through a function that is no bridge
        Read(table, (in Dmar dmar) =>
        {
            Assert.True(dmar.TryGetReservation(0, out var device, out var first, out var last));
            Assert.Equal((0x0010u, 0x7C00_0000UL, 0x7FFF_FFFFUL), (device, first, last));
            Assert.True(dmar.TryGetReservation(1, out device, out _, out _));
            Assert.Equal(0x0322u, device);                                  // 00:1c.0, 02:01.0, 03:04.2
            for (var i = 2; i < 4; i++)
            {
                Assert.True(dmar.TryGetReservation(i, out _, out first, out last));
                Assert.True(last < first);
            }

            Assert.False(dmar.TryGetReservation(4, out _, out _, out _));
        });
    }

    [Fact]
    public void ADamagedTableIsRefusedWhole()
    {
        var whole = Table(Unit(0xFED9_0000, false, 0, Scope(1, 0, 2, 0)), Reserved(0x1000, 0x1FFF, 0, Scope(1, 0, 2, 0)));
        Assert.True(IsRead(whole));
        for (var length = 36; length < whole.Length; length++)
            Assert.Equal(length is 48 or 72, IsRead(whole[..length]));      // the ends of the structures
        foreach (var (at, value) in new (int, byte)[] { (50, 0), (50, 3), (50, 255), (50, 20), (65, 0), (65, 7), (65, 6), (65, 9), (65, 200) })
        {
            var damaged = (byte[])whole.Clone();
            damaged[at] = value;
            Assert.False(IsRead(damaged), $"byte {at} as {value}");
        }
    }

    [Fact]
    public void AnyBytesAreReadWithinTheTable()
    {
        var random = new Random(73);
        for (var round = 0; round < 20_000; round++)
        {
            var bytes = Table(Unit(0xFED9_0000, false, 0, Scope(1, 0, 2, 0), Scope(2, 0, 0x1C, 0, 1, 0)), Reserved(0x1000, 0x1FFF, 0, Scope(1, 0, 2, 0)));
            for (var i = 0; i < 3; i++)
                bytes[random.Next(48, bytes.Length)] = (byte)random.Next(256);
            using var guarded = new NativeBuffer(bytes.Length);
            bytes.CopyTo(new Span<byte>(guarded.Pointer, bytes.Length));
            if (!Dmar.TryRead(guarded.Pointer, (uint)bytes.Length, &Configuration, out var dmar))
                continue;
            dmar.UnitOf((uint)random.Next(0x1_0000));
            for (var i = 0; i < 8; i++)
                dmar.TryGetReservation(i, out _, out _, out _);
        }
    }

    [Fact]
    public void EntriesAndDescriptorsHaveTheirBits()
    {
        Assert.Equal(0x0AB2UL, VtdFormat.ContextHigh(0xA, 4) | 0xB0);                       // DID at 87:72, AW at 66:64
        Assert.Equal(0x0A01UL, VtdFormat.ContextHigh(0xA, 3));
        Assert.Equal(0xAu, VtdFormat.DomainOf(VtdFormat.ContextHigh(0xA, 4)));
        Assert.Equal(0x0000_0108_000A_0031UL, VtdFormat.InvalidateContext(0x108, 0xA));     // figure 6-1
        Assert.Equal(0x11UL, VtdFormat.InvalidateAllContexts);
        Assert.Equal(0x000A_00E2UL, VtdFormat.InvalidateDomain(0xA));                       // figure 6-3
        Assert.Equal(0xD2UL, VtdFormat.InvalidateAllDomains);
        Assert.Equal(0x0000_0007_0000_0025UL, VtdFormat.Wait(7));                           // figure 6-9
    }

    [Fact]
    public void AFaultRecordSaysWhichDeviceDidWhat()
    {
        Assert.False(VtdFormat.TryReadFault(0x0000_0006_0000_0108, out _, out _, out _));
        Assert.True(VtdFormat.TryReadFault(0x8000_0005_0000_0108, out var device, out var reason, out var isWrite));
        Assert.Equal((0x108u, 5u, true), (device, reason, isWrite));
        Assert.True(VtdFormat.TryReadFault(0xC000_0006_0000_0108, out _, out reason, out isWrite));
        Assert.Equal((6u, false), (reason, isWrite));
    }

    [Fact]
    public void TablesOpenAPageAndCleanEachEntryOnTheWay()
    {
        var memory = _pool.Memory;
        Assert.True(PageTableEditor<Vtd48PageTableFormat>.TryCreateRoot(memory, out var root));
        s_cleaned.Clear();
        const ulong page = 0x1234_5678_9000;
        Assert.Equal(MapResult.Mapped, IdentityTables<Vtd48PageTableFormat>.Map(memory, root, new PhysAddr(page), 1UL << 46, &Cleaned));
        Assert.Equal(4, s_cleaned.Count);
        Assert.Equal(page | 3, *(ulong*)s_cleaned[3]);
        Assert.Equal(MapResult.NotCanonical, IdentityTables<Vtd48PageTableFormat>.Map(memory, root, new PhysAddr(1UL << 46), 1UL << 46, &Cleaned));

        // The last page of a table takes the tables with it, so the entry that was cleared is the root's.
        s_cleaned.Clear();
        IdentityTables<Vtd48PageTableFormat>.Unmap(memory, root, new PhysAddr(page), &Cleaned);
        Assert.Equal(0UL, *(ulong*)Assert.Single(s_cleaned));
        Assert.Equal(1, _pool.InUse);

        Assert.Equal(MapResult.Mapped, IdentityTables<Vtd48PageTableFormat>.Map(memory, root, new PhysAddr(page), 1UL << 46, null));
        IdentityTables<Vtd48PageTableFormat>.Destroy(memory, root);
        Assert.Equal(0, _pool.InUse);
    }

    [Fact]
    public void ThreeLevelsHold39Bits()
    {
        var memory = _pool.Memory;
        Assert.True(PageTableEditor<Vtd39PageTableFormat>.TryCreateRoot(memory, out var root));
        const ulong page = (1UL << 39) - 4096;
        Assert.Equal(MapResult.Mapped, IdentityTables<Vtd39PageTableFormat>.Map(memory, root, new PhysAddr(page), 1UL << 39, null));
        Assert.Equal(3, _pool.InUse);
        Assert.True(PageTableEditor<Vtd39PageTableFormat>.Translate(memory, root, new VirtAddr(page), out var at, out _, out _));
        Assert.Equal(page, at.Value);
        IdentityTables<Vtd39PageTableFormat>.Destroy(memory, root);
    }

    private delegate void Check(in Dmar dmar);

    private static void Read(byte[] table, Check check)
    {
        fixed (byte* at = table)
        {
            Assert.True(Dmar.TryRead(at, (uint)table.Length, &Configuration, out var dmar));
            check(dmar);
        }
    }

    private static bool IsRead(byte[] table)
    {
        fixed (byte* at = table)
            return Dmar.TryRead(at, (uint)table.Length, &Configuration, out _);
    }

    private static void Cleaned(ulong address, ulong bytes) => s_cleaned.Add(address);

    // Header type at 0x0C and bus numbers at 0x18 (PCI-to-PCI bridge architecture specification, 3.2).
    private static uint Configuration(uint requesterId, uint offset) => (requesterId, offset) switch
    {
        (Bridge or InnerBridge, 0x0C) => 0x0081_0000,
        (Bridge, 0x18) => 0x0005_0200,
        (InnerBridge, 0x18) => 0x0003_0302,
        (0x00E8, 0x0C) => 0,
        _ => uint.MaxValue,
    };

    private static byte[] Table(params byte[][] structures) => [.. new byte[48], .. structures.SelectMany(bytes => bytes)];

    private static byte[] Unit(ulong registers, bool isRest, ushort segment, params byte[][] scopes) =>
        Structure(0, 16, scopes, bytes =>
        {
            bytes[4] = isRest ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), segment);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(8), registers);
        });

    private static byte[] Reserved(ulong first, ulong last, ushort segment, params byte[][] scopes) =>
        Structure(1, 24, scopes, bytes =>
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), segment);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(8), first);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(16), last);
        });

    private static byte[] Structure(byte type, int header, byte[][] scopes, Action<byte[]> fill)
    {
        byte[] bytes = [.. new byte[header], .. scopes.SelectMany(scope => scope)];
        bytes[0] = type;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), (ushort)bytes.Length);
        fill(bytes);
        return bytes;
    }

    private static byte[] Scope(byte type, byte bus, params byte[] path) => [type, (byte)(6 + path.Length), 0, 0, 0, bus, .. path];
}
