using DotKernel.Hal.DeviceTree;
using DotKernel.Hal.RiscV64;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>
/// The words that the RISC-V IOMMU reads and writes (#73), with the bit positions of its specification, 20260222, and a PCI host's
/// <c>iommu-map</c>.
/// </summary>
public sealed unsafe class RiscVIommuTests
{
    [Theory]
    [InlineData(false, 0x12_3456, 0x56, 0x68, 0x12)]           // figures 10 and 11: 7, 9 and 8 bits, or 6, 9 and 9
    [InlineData(true, 0x12_3456, 0x16, 0xD1, 0x24)]
    [InlineData(false, 0xFF_FFFF, 0x7F, 0x1FF, 0xFF)]
    public void ADeviceIdPicksItsEntries(bool isExtended, uint device, uint context, uint middle, uint top)
    {
        Assert.Equal(context, RiscVIommuFormat.Index(device, 0, isExtended));
        Assert.Equal(middle, RiscVIommuFormat.Index(device, 1, isExtended));
        Assert.Equal(top, RiscVIommuFormat.Index(device, 2, isExtended));
    }

    [Theory]
    [InlineData(1, false, 0x7F)]
    [InlineData(2, false, 0xFFFF)]
    [InlineData(3, false, 0xFF_FFFF)]
    [InlineData(1, true, 0x3F)]
    [InlineData(2, true, 0x7FFF)]
    [InlineData(3, true, 0xFF_FFFF)]
    public void ADirectoryHoldsDevicesByItsLevels(int levels, bool isExtended, uint last) => Assert.Equal(last, RiscVIommuFormat.LastDevice(levels, isExtended));

    [Fact]
    public void EntriesPointWhereTheyShould()
    {
        const ulong at = 0x00FF_FFFF_FFFF_F000;
        Assert.Equal(at >> 2, RiscVIommuFormat.Pointer(at));
        Assert.Equal(at, RiscVIommuFormat.Address(RiscVIommuFormat.Pointer(at) | RiscVIommuFormat.Valid));
        Assert.Equal((9UL << 60) | 0x8_1234, RiscVIommuFormat.FirstStage(0x8123_4000, isSv48: true));
        Assert.Equal((8UL << 60) | 0x8_1234, RiscVIommuFormat.FirstStage(0x8123_4000, isSv48: false));
        Assert.Equal(0xAB000UL, RiscVIommuFormat.Attributes(0xAB));
    }

    [Fact]
    public void CommandsHaveTheirBits()
    {
        Assert.Equal(0x1_000A_B001UL, RiscVIommuFormat.InvalidateSpace(0xAB));
        Assert.Equal(0x01UL, RiscVIommuFormat.InvalidateAllSpaces);
        Assert.Equal(0x0001_0802_0000_0003UL, RiscVIommuFormat.InvalidateDevice(0x108));
        Assert.Equal(0x03UL, RiscVIommuFormat.InvalidateAllDevices);
        Assert.Equal(0x3002UL, RiscVIommuFormat.Fence);
    }

    [Theory]
    [InlineData(2, 258, false)]
    [InlineData(3, 258, true)]
    [InlineData(6, 256, false)]
    [InlineData(7, 256, true)]
    [InlineData(3, 13, false)]          // the cause goes before the type
    [InlineData(2, 15, true)]
    [InlineData(3, 5, false)]
    [InlineData(2, 7, true)]
    public void AFaultSaysWhichDeviceDidWhat(uint type, uint because, bool isWrite)
    {
        Assert.True(RiscVIommuFormat.TryReadFault((0x108UL << 40) | ((ulong)type << 34) | because, out var device, out var cause, out var wrote));
        Assert.Equal(0x108u, device);
        Assert.Equal(because, cause);
        Assert.Equal(isWrite, wrote);
    }

    [Fact]
    public void ARecordOfNoAccessIsNoFault() => Assert.False(RiscVIommuFormat.TryReadFault(260, out _, out _, out _));

    [Fact]
    public void AnIommuMapSaysWhoIsBehindIt()
    {
        // As QEMU writes it for an IOMMU that is a PCI device at 0x8, and one entry of another IOMMU.
        var cells = Cells(0, 0x8000, 0x100, 8, 9, 0x8000, 0x109, 0xFFF7, 8, 0x9000, 0, 1);
        fixed (byte* at = cells)
        {
            var map = new IdMap(at, (uint)cells.Length);
            Assert.True(map.TryFind(7, 0x8000, out var id));
            Assert.Equal(0x107u, id);
            Assert.False(map.TryFind(8, 0x8000, out _));
            Assert.True(map.TryFind(8, 0x9000, out id));
            Assert.Equal(0u, id);
            Assert.True(map.TryFind(0xFFFF, 0x8000, out id));
            Assert.Equal(0x1_00FFu, id);
            Assert.False(map.TryFind(0x1_0000, 0x8000, out _));
            Assert.True(map.TryFindRequester(0x109, 0x8000, out var requester));
            Assert.Equal(9u, requester);
            Assert.False(map.TryFindRequester(0x108, 0x8000, out _));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(15)]
    [InlineData(31)]
    public void ACutMapIsReadUpToItsLastWholeEntry(int length)
    {
        var cells = Cells(0, 1, 0, 1, 1, 1, 1, 1);
        fixed (byte* at = cells)
        {
            var map = new IdMap(at, (uint)length);
            Assert.Equal(length >= 16, map.TryFind(0, 1, out _));
            Assert.False(map.TryFind(1, 1, out _));
        }
    }

    [Fact]
    public void ACountThatWrapsReachesNoFurther()
    {
        var cells = Cells(0xFFFF_FFF0, 1, 0, 0xFFFF_FFFF);
        fixed (byte* at = cells)
            Assert.False(new IdMap(at, (uint)cells.Length).TryFind(5, 1, out _));
    }

    private static byte[] Cells(params uint[] cells) => [.. cells.SelectMany(cell => BitConverter.GetBytes(cell).Reverse())];
}
