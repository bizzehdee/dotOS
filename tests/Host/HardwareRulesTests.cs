using DotKernel.Core.Hardware;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>
/// The carving rules of the hardware root (#54): no driver may be given RAM, kernel or bootloader memory, ACPI NVS, a
/// range the kernel drives, or another driver's range; ACPI tables only read-only.
/// </summary>
public sealed unsafe class HardwareRulesTests
{
    private static readonly MemoryRange[] Map =
    [
        new() { Base = 0x0000_0000, Length = 0x0009_F000, Type = 0 },        // usable
        new() { Base = 0x0010_0000, Length = 0x0010_0000, Type = 6 },        // kernel and modules
        new() { Base = 0x0020_0000, Length = 0x7FD0_0000, Type = 0 },        // usable, up to the ACPI tables
        new() { Base = 0x7FF0_0000, Length = 0x0001_0000, Type = 2 },        // ACPI reclaimable
        new() { Base = 0x7FF1_0000, Length = 0x0001_0000, Type = 3 },        // ACPI NVS
        new() { Base = 0x8000_0000, Length = 0x0040_0000, Type = 7 },        // framebuffer
        new() { Base = 0xFEC0_0000, Length = 0x0000_1000, Type = 1 },        // reserved
    ];

    private static MmioVerdict Classify(ulong address, ulong bytes, params MemoryRange[] taken)
    {
        fixed (MemoryRange* map = Map)
        fixed (MemoryRange* t = taken)
            return HardwareRules.Classify(address, bytes, map, Map.Length, t, taken.Length);
    }

    [Theory]
    [InlineData(0x0000_1000UL)]          // usable RAM
    [InlineData(0x0010_0000UL)]          // the kernel
    [InlineData(0x7FF1_0000UL)]          // ACPI NVS
    public void NeverRamKernelOrNvs(ulong address) => Assert.Equal(MmioVerdict.Refused, Classify(address, 0x1000));

    [Fact]
    public void AcpiTablesOnlyReadOnly() => Assert.Equal(MmioVerdict.ReadOnly, Classify(0x7FF0_0000, 0x1000));

    [Theory]
    [InlineData(0x8000_0000UL)]          // the framebuffer
    [InlineData(0xFE00_0000UL)]          // an unlisted hole (PCI BARs)
    [InlineData(0xFEC0_0000UL)]          // reserved
    public void DevicesAndFramebuffersAreAllowed(ulong address) => Assert.Equal(MmioVerdict.Allowed, Classify(address, 0x1000));

    [Fact]
    public void ARangeThatTouchesRamAnywhereIsRefused() => Assert.Equal(MmioVerdict.Refused, Classify(0x7FE0_0000, 0x0020_0000));

    [Fact]
    public void TakenRangesAreNeverGivenTwice()
    {
        var taken = new MemoryRange { Base = 0xFE00_0000, Length = 0x2000 };
        Assert.Equal(MmioVerdict.Refused, Classify(0xFE00_1000, 0x1000, taken));
        Assert.Equal(MmioVerdict.Allowed, Classify(0xFE00_2000, 0x1000, taken));
    }

    [Theory]
    [InlineData(0xFE00_0800UL, 0x1000UL)]  // not page-aligned
    [InlineData(0xFE00_0000UL, 0x0800UL)]  // not whole pages
    [InlineData(0xFE00_0000UL, 0UL)]
    [InlineData(0xFFFF_FFFF_FFFF_F000UL, 0x2000UL)]  // wraps
    public void MalformedRangesAreRefused(ulong address, ulong bytes) => Assert.Equal(MmioVerdict.Refused, Classify(address, bytes));

    [Fact]
    public void PortAndLineRangesMustBeFree()
    {
        MemoryRange[] taken = [new() { Base = 0x3F8, Length = 8 }, new() { Base = 0x40, Length = 4 }];
        fixed (MemoryRange* t = taken)
        {
            Assert.True(HardwareRules.IsFree(0x70, 2, t, taken.Length));
            Assert.False(HardwareRules.IsFree(0x3FC, 2, t, taken.Length));
            Assert.False(HardwareRules.IsFree(0x3F0, 0x10, t, taken.Length));
            Assert.False(HardwareRules.IsFree(0x70, 0, t, taken.Length));
        }
    }
}
