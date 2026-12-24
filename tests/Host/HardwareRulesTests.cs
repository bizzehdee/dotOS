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

    private static FirmwarePage ClassifyFirmware(ulong page, MemoryRange[]? kernel = null, MemoryRange[]? taken = null)
    {
        fixed (MemoryRange* map = Map)
        fixed (MemoryRange* k = kernel)
        fixed (MemoryRange* t = taken)
            return HardwareRules.ClassifyFirmware(page, map, Map.Length, k, kernel?.Length ?? 0, t, taken?.Length ?? 0);
    }

    [Fact]
    public void FirmwaresCodeReachesItsOwnMemoryAndRegistersOnly()
    {
        Assert.Equal(FirmwarePage.Refused, ClassifyFirmware(0x0000_1000));          // usable RAM
        Assert.Equal(FirmwarePage.Refused, ClassifyFirmware(0x0010_0000));          // the kernel
        Assert.Equal(FirmwarePage.Refused, ClassifyFirmware(0x8000_0000));          // the framebuffer
        Assert.Equal(FirmwarePage.ReadOnlyMemory, ClassifyFirmware(0x7FF0_0000));   // the ACPI tables
        Assert.Equal(FirmwarePage.Memory, ClassifyFirmware(0x7FF1_0000));           // ACPI NVS
        Assert.Equal(FirmwarePage.Device, ClassifyFirmware(0xFEC0_0000));           // reserved
        Assert.Equal(FirmwarePage.Device, ClassifyFirmware(0xFE00_0000));           // an unlisted hole
        Assert.Equal(FirmwarePage.Refused, ClassifyFirmware(1UL << 48));            // past what page tables hold
        Assert.Equal(FirmwarePage.Refused, ClassifyFirmware(0xFE00_0800));          // not a page
        // Right after RAM.
        Assert.Equal(FirmwarePage.Device, ClassifyFirmware(0x0009_F000));
        MemoryRange[] held = [new() { Base = 0xFE00_0000, Length = 0x2000 }];
        Assert.Equal(FirmwarePage.Refused, ClassifyFirmware(0xFE00_1000, kernel: held));
        Assert.Equal(FirmwarePage.Refused, ClassifyFirmware(0xFE00_1000, taken: held));
        Assert.Equal(FirmwarePage.Device, ClassifyFirmware(0xFE00_2000, held, held));
    }

    [Theory]
    [InlineData(0x0F, 1, true)]
    [InlineData(0x10, 1, false)]
    [InlineData(0x1F, 2, true)]         // reaches the PIC
    [InlineData(0x62, 1, false)]        // the embedded controller
    [InlineData(0x66, 1, false)]
    [InlineData(0x72, 2, false)]        // the second bank of CMOS memory
    [InlineData(0x80, 1, false)]
    [InlineData(0x80, 4, true)]         // POST codes, but also the DMA page registers
    [InlineData(0xB2, 1, false)]        // system management
    [InlineData(0xDF, 1, true)]
    [InlineData(0xCD8, 12, false)]      // QEMU's CPU hot-plug
    [InlineData(0xCF9, 1, true)]
    [InlineData(0xD00, 1, false)]
    public void LegacyPortsAreKeptFromFirmwaresCode(ulong first, ulong count, bool isProtected) =>
        Assert.Equal(isProtected, HardwareRules.IsProtectedPort(first, count));

    [Theory]
    [InlineData(0x04, 2, false)]        // command: bus mastering
    [InlineData(0x10, 4, false)]        // where it is in memory
    [InlineData(0x3C, 1, true)]         // the interrupt line
    [InlineData(0x3C, 4, false)]
    [InlineData(0x3D, 1, false)]
    [InlineData(0x40, 4, true)]
    [InlineData(0xFFC, 4, true)]
    public void AFunctionsHeaderIsNotFirmwaresToWrite(ulong register, ulong bytes, bool allowed) =>
        Assert.Equal(allowed, HardwareRules.MayWritePci(register, bytes));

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

    [Fact]
    public void ALineIsSharedByThoseWhoAllAskForItInTheSameWay()
    {
        var held = HardwareRules.LineUse(activeLow: true, shared: true);
        Assert.False(HardwareRules.TryShareLine(ref held, HardwareRules.LineUse(activeLow: false, shared: true)));
        Assert.False(HardwareRules.TryShareLine(ref held, HardwareRules.LineUse(activeLow: true, shared: false)));
        Assert.True(HardwareRules.TryShareLine(ref held, HardwareRules.LineUse(activeLow: true, shared: true)));
        // Two holders, so the line is free only after both have left; how it is held does not change meanwhile.
        Assert.True(HardwareRules.LeaveLine(ref held));
        Assert.False(HardwareRules.TryShareLine(ref held, HardwareRules.LineUse(activeLow: false, shared: true)));
        Assert.False(HardwareRules.LeaveLine(ref held));

        var alone = HardwareRules.LineUse(activeLow: true, shared: false);
        Assert.False(HardwareRules.TryShareLine(ref alone, HardwareRules.LineUse(activeLow: true, shared: true)));
        Assert.False(HardwareRules.LeaveLine(ref alone));
    }

    // ACPI 6.x, "Global Lock": bit 0 says that someone waits, bit 1 that it is taken.
    [Theory]
    [InlineData(0u, 2u, true)]
    [InlineData(1u, 2u, true)]
    [InlineData(2u, 3u, false)]
    [InlineData(3u, 3u, false)]
    [InlineData(0xABCD_0000u, 0xABCD_0002u, true)]
    public void TheGlobalLockIsTakenOrWaitedFor(uint word, uint after, bool isTaken)
    {
        Assert.Equal(after, HardwareRules.TakeLock(word, out var taken));
        Assert.Equal(isTaken, taken);
    }

    [Fact]
    public void GivingTheGlobalLockBackTellsWhetherSomeoneWaits()
    {
        Assert.Equal(0u, HardwareRules.GiveLock(2, out var isAwaited));
        Assert.False(isAwaited);
        Assert.Equal(0xABCD_0000u, HardwareRules.GiveLock(0xABCD_0003, out isAwaited));
        Assert.True(isAwaited);
    }
}
