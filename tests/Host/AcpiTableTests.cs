using DotOS.Abi;
using DotKernel.Hal.Acpi;
using DotOS.Tests.Host.Infrastructure;
using Xunit;

namespace DotOS.Tests.Host;

public sealed unsafe class AcpiTableTests
{
    [Fact]
    public void AnAcpi2RsdpLeadsThroughTheXsdtToEveryTable()
    {
        using var image = new AcpiImage();
        var madt = image.Place(AcpiImage.Table("APIC", new ByteWriter().U32(0xFEE0_0000).U32(1).ToArray()));
        var hpet = image.Place(AcpiImage.Table("HPET", new byte[20]));
        var xsdt = image.Place(AcpiImage.Xsdt(madt, hpet));
        var rsdp = image.Place(AcpiImage.Rsdp(2, rsdt: 0, xsdt));

        Assert.True(AcpiTables.TryOpen(image.Window, rsdp, out var tables, out var failure), failure.ToString());
        Assert.Equal(2, tables.RsdpRevision);
        Assert.True(tables.Extended);
        Assert.Equal(2, tables.TableCount);
        Assert.True(tables.TryFind(Madt.Signature, out var found, out var length));
        Assert.True(image.At(madt) == found);
        Assert.Equal(44u, length);
        Assert.True(tables.TryFind(HpetTable.Signature, out _, out _));
        Assert.False(tables.TryFind(Fadt.Signature, out _, out _));
    }

    [Fact]
    public void AnAcpi1RsdpUsesTheRsdt()
    {
        using var image = new AcpiImage();
        var madt = image.Place(AcpiImage.Table("APIC", new byte[8]));
        var rsdt = image.Place(AcpiImage.Rsdt((uint)madt));
        var rsdp = image.Place(AcpiImage.Rsdp(0, (uint)rsdt));

        Assert.True(AcpiTables.TryOpen(image.Window, rsdp, out var tables, out _));
        Assert.False(tables.Extended);
        Assert.Equal(1, tables.TableCount);
        Assert.True(tables.TryFind(Madt.Signature, out _, out _));
    }

    [Fact]
    public void ARevision2RsdpWithoutAnXsdtFallsBackToTheRsdt()
    {
        using var image = new AcpiImage();
        var madt = image.Place(AcpiImage.Table("APIC", new byte[8]));
        var rsdt = image.Place(AcpiImage.Rsdt((uint)madt));
        var rsdp = image.Place(AcpiImage.Rsdp(2, (uint)rsdt, xsdt: 0));

        Assert.True(AcpiTables.TryOpen(image.Window, rsdp, out var tables, out _));
        Assert.False(tables.Extended);
    }

    [Fact]
    public void AnRsdpWithABadChecksumOrSignatureIsRefused()
    {
        using var image = new AcpiImage();
        var xsdt = image.Place(AcpiImage.Xsdt());
        var badChecksum = image.Place(AcpiImage.Rsdp(2, 0, xsdt, breakChecksum: true));
        var badSignature = AcpiImage.Rsdp(2, 0, xsdt);
        badSignature[0] = (byte)'X';

        Assert.False(AcpiTables.TryOpen(image.Window, badChecksum, out _, out var failure));
        Assert.Equal(AcpiOpenFailure.RsdpInvalid, failure);
        Assert.False(AcpiTables.TryOpen(image.Window, image.Place(badSignature), out _, out failure));
        Assert.Equal(AcpiOpenFailure.RsdpInvalid, failure);
    }

    [Fact]
    public void AnRsdpOutsideTheWindowIsNotRead()
    {
        using var image = new AcpiImage();
        var xsdt = image.Place(AcpiImage.Xsdt());
        var rsdp = image.Place(AcpiImage.Rsdp(2, 0, xsdt));
        image.Range = (AcpiImage.PhysicalBase, rsdp - AcpiImage.PhysicalBase);

        Assert.False(AcpiTables.TryOpen(image.Window, rsdp, out _, out var failure));
        Assert.Equal(AcpiOpenFailure.RsdpUnreadable, failure);
    }

    [Fact]
    public void ARootTableWithABadChecksumOrTheWrongSignatureIsRefused()
    {
        using var image = new AcpiImage();
        var badSum = image.Place(AcpiImage.Table("XSDT", new byte[8], breakChecksum: true));
        var wrongName = image.Place(AcpiImage.Table("RSDT", new byte[8]));

        Assert.False(AcpiTables.TryOpen(image.Window, image.Place(AcpiImage.Rsdp(2, 0, badSum)), out _, out var failure));
        Assert.Equal(AcpiOpenFailure.RootInvalid, failure);
        Assert.False(AcpiTables.TryOpen(image.Window, image.Place(AcpiImage.Rsdp(2, 0, wrongName)), out _, out failure));
        Assert.Equal(AcpiOpenFailure.RootInvalid, failure);
    }

    [Fact]
    public void ARootTableThatRunsPastTheWindowIsUnreadable()
    {
        using var image = new AcpiImage();
        var rsdp = image.Place(AcpiImage.Rsdp(2, 0, AcpiImage.PhysicalBase + 48));
        var xsdt = image.Place(AcpiImage.Xsdt(0x1000, 0x2000));
        Assert.Equal(AcpiImage.PhysicalBase + 48, xsdt);
        image.Range = (AcpiImage.PhysicalBase, xsdt - AcpiImage.PhysicalBase + 40);   // the header, not the entries

        Assert.False(AcpiTables.TryOpen(image.Window, rsdp, out _, out var failure));
        Assert.Equal(AcpiOpenFailure.RootUnreadable, failure);
    }

    [Fact]
    public void TablesThatFailTheirChecksOrLieOutsideTheWindowAreSkipped()
    {
        using var image = new AcpiImage();
        var broken = image.Place(AcpiImage.Table("APIC", new byte[8], breakChecksum: true));
        var good = image.Place(AcpiImage.Table("APIC", new ByteWriter().U32(0xFEE0_0000).U32(0).ToArray()));
        var xsdt = image.Place(AcpiImage.Xsdt(0xDEAD_0000, broken, good));
        var rsdp = image.Place(AcpiImage.Rsdp(2, 0, xsdt));

        Assert.True(AcpiTables.TryOpen(image.Window, rsdp, out var tables, out _));
        Assert.True(tables.TryFind(Madt.Signature, out var found, out _));
        Assert.True(image.At(good) == found);
    }

    [Fact]
    public void ATableShorterThanItsHeaderIsSkipped()
    {
        using var image = new AcpiImage();
        var table = AcpiImage.Table("APIC", []);
        table[4] = 35;
        var shortTable = image.Place(table);
        var xsdt = image.Place(AcpiImage.Xsdt(shortTable));
        var rsdp = image.Place(AcpiImage.Rsdp(2, 0, xsdt));

        Assert.True(AcpiTables.TryOpen(image.Window, rsdp, out var tables, out _));
        Assert.False(tables.TryFind(Madt.Signature, out _, out _));
    }

    [Fact]
    public void TheMadtHeaderAndEveryEntryTypeTheKernelUsesAreRead()
    {
        var body = new ByteWriter()
            .U32(0xFEE0_0000).U32(1)                                            // LAPIC address, PCAT_COMPAT
            .U8(0).U8(8).U8(0).U8(0).U32(1)                                     // Local APIC: UID 0, ID 0, enabled
            .U8(0).U8(8).U8(1).U8(3).U32(0)                                     // Local APIC: UID 1, ID 3, disabled
            .U8(1).U8(12).U8(4).U8(0).U32(0xFEC0_0000).U32(0)                   // IOAPIC 4 at 0xFEC00000, GSI 0
            .U8(2).U8(10).U8(0).U8(0).U32(2).U16(0)                             // ISA IRQ 0 -> GSI 2, conforming
            .U8(2).U8(10).U8(0).U8(9).U32(9).U16(0b1111)                        // ISA IRQ 9 -> GSI 9, level, active low
            .U8(4).U8(6).U8(0xFF).U16(0b0101).U8(1)                             // NMI on LINT1, all processors
            .U8(5).U8(12).U16(0).U64(0x1_FEE0_0000)                             // LAPIC address override
            .U8(9).U8(16).U16(0).U32(0x100).U32(2).U32(7)                       // x2APIC 0x100, online-capable, UID 7
            .U8(0xA).U8(12).U16(0b0101).U32(7).U8(0).Zeros(3)                   // x2APIC NMI on LINT0, UID 7
            .U8(0x7F).U8(4).U16(0)                                              // a type the kernel ignores
            .ToArray();
        using var image = new AcpiImage();
        var physical = image.Place(AcpiImage.Table("APIC", body));

        Assert.True(Madt.TryRead(image.At(physical), (uint)(36 + body.Length), out var madt));
        Assert.Equal(0xFEE0_0000u, madt.LocalInterruptControllerAddress);
        Assert.True(madt.HasLegacyPics);

        var entries = madt.Entries;
        var types = new List<byte>();
        while (entries.TryNext(out var entry))
        {
            types.Add(entry.Type);
            switch (types.Count)
            {
                case 1:
                    Assert.True(entry.TryReadLocalApic(out var id, out var uid, out var usable));
                    Assert.Equal((0u, 0u, true), (id, uid, usable));
                    Assert.False(entry.TryReadIoApic(out _, out _, out _));
                    break;
                case 2:
                    Assert.True(entry.TryReadLocalApic(out id, out uid, out usable));
                    Assert.Equal((3u, 1u, false), (id, uid, usable));
                    break;
                case 3:
                    Assert.True(entry.TryReadIoApic(out var ioId, out var address, out var gsiBase));
                    Assert.Equal(((byte)4, 0xFEC0_0000u, 0u), (ioId, address, gsiBase));
                    break;
                case 4:
                    Assert.True(entry.TryReadInterruptSourceOverride(out var bus, out var source, out var gsi, out var flags));
                    Assert.Equal(((byte)0, (byte)0, 2u), (bus, source, gsi));
                    Assert.False(flags.IsActiveLow(busDefault: false));
                    Assert.False(flags.IsLevelTriggered(busDefault: false));
                    break;
                case 5:
                    Assert.True(entry.TryReadInterruptSourceOverride(out _, out source, out gsi, out flags));
                    Assert.Equal(((byte)9, 9u), (source, gsi));
                    Assert.True(flags.IsActiveLow(busDefault: false));
                    Assert.True(flags.IsLevelTriggered(busDefault: false));
                    break;
                case 6:
                    Assert.True(entry.TryReadLocalNmi(out uid, out flags, out var lint));
                    Assert.Equal((MadtEntry.AllProcessors, (byte)1), (uid, lint));
                    Assert.False(flags.IsActiveLow(busDefault: true));
                    Assert.False(flags.IsLevelTriggered(busDefault: true));
                    break;
                case 7:
                    Assert.True(entry.TryReadLocalApicAddressOverride(out var overridden));
                    Assert.Equal(0x1_FEE0_0000UL, overridden);
                    break;
                case 8:
                    Assert.True(entry.TryReadLocalApic(out id, out uid, out usable));
                    Assert.Equal((0x100u, 7u, true), (id, uid, usable));
                    break;
                case 9:
                    Assert.True(entry.TryReadLocalNmi(out uid, out _, out lint));
                    Assert.Equal((7u, (byte)0), (uid, lint));
                    break;
            }
        }

        Assert.Equal([0, 0, 1, 2, 2, 4, 5, 9, 0xA, 0x7F], types);
    }

    [Theory]
    [InlineData(0)]         // a zero length would loop forever
    [InlineData(1)]         // a length below the type and length bytes
    [InlineData(200)]       // a length past the end of the table
    public void ABrokenMadtEntryEndsTheWalk(byte badLength)
    {
        var body = new ByteWriter()
            .U32(0xFEE0_0000).U32(0)
            .U8(0).U8(8).U8(0).U8(0).U32(1)
            .U8(0).U8(8).U8(1).U8(1).U32(1)
            .U8(1).U8(badLength).Zeros(10)
            .ToArray();
        using var image = new AcpiImage();
        var physical = image.Place(AcpiImage.Table("APIC", body));
        Assert.True(Madt.TryRead(image.At(physical), (uint)(36 + body.Length), out var madt));

        var entries = madt.Entries;
        var count = 0;
        while (entries.TryNext(out _))
            count++;

        Assert.Equal(2, count);
    }

    [Fact]
    public void AMadtShorterThanItsFixedFieldsIsRefused()
    {
        using var image = new AcpiImage();
        var physical = image.Place(AcpiImage.Table("APIC", new byte[7]));
        Assert.False(Madt.TryRead(image.At(physical), 43, out _));
    }

    [Fact]
    public void TheHpetTableGivesTheRegisterBlockInMemory()
    {
        using var image = new AcpiImage();
        var memory = image.Place(AcpiImage.Table("HPET", HpetBody(space: 0, 0xFED0_0000)));
        var io = image.Place(AcpiImage.Table("HPET", HpetBody(space: 1, 0xFED0_0000)));
        var zero = image.Place(AcpiImage.Table("HPET", HpetBody(space: 0, 0)));

        Assert.True(HpetTable.TryReadBase(image.At(memory), 56, out var address));
        Assert.Equal(0xFED0_0000UL, address);
        Assert.False(HpetTable.TryReadBase(image.At(io), 56, out _));
        Assert.False(HpetTable.TryReadBase(image.At(zero), 56, out _));
        Assert.False(HpetTable.TryReadBase(image.At(memory), 51, out _));   // cuts the address short
    }

    [Fact]
    public void TheFadtPmTimerComesFromTheExtendedBlockWhenSet()
    {
        using var image = new AcpiImage();
        var fadt = image.Place(AcpiImage.Table("FACP", FadtBody(port: 0x608, length: 4, flags: 1 << 8, extendedSpace: 0, extendedAddress: 0xFED0_1000)));

        Assert.True(Fadt.TryReadPmTimer(image.At(fadt), 276, out var block));
        Assert.False(block.IsPort);
        Assert.Equal(0xFED0_1000UL, block.Address);
        Assert.True(block.Is32Bit);
    }

    [Fact]
    public void TheFadtPmTimerFallsBackToTheLegacyPortBlock()
    {
        using var image = new AcpiImage();
        var fadt = image.Place(AcpiImage.Table("FACP", FadtBody(port: 0x608, length: 4, flags: 0, extendedSpace: 1, extendedAddress: 0)));
        var shortFadt = image.Place(AcpiImage.Table("FACP", FadtBody(port: 0x408, length: 4, flags: 0, extendedSpace: 1, extendedAddress: 0)[..80]));

        Assert.True(Fadt.TryReadPmTimer(image.At(fadt), 276, out var block));
        Assert.True(block.IsPort);
        Assert.Equal(0x608UL, block.Address);
        Assert.False(block.Is32Bit);
        Assert.True(Fadt.TryReadPmTimer(image.At(shortFadt), 116, out block));
        Assert.Equal(0x408UL, block.Address);
    }

    [Theory]
    [InlineData(0x608u, 0, 1u << 20)]   // hardware-reduced ACPI has no PM timer
    [InlineData(0x608u, 0, 0u)]         // PM_TMR_LEN 0: no timer
    [InlineData(0u, 4, 0u)]             // no port
    public void NoPmTimerIsReportedWhenTheFadtDescribesNone(uint port, byte length, uint flags)
    {
        using var image = new AcpiImage();
        var fadt = image.Place(AcpiImage.Table("FACP", FadtBody(port, length, flags, extendedSpace: 1, extendedAddress: 0)));
        Assert.False(Fadt.TryReadPmTimer(image.At(fadt), 276, out _));
    }

    [Fact]
    public void TheFadtNamesTheEventInterruptAndTheFacs()
    {
        var body = FadtBody(port: 0x608, length: 4, flags: 0, extendedSpace: 1, extendedAddress: 0);
        (body[36 - 36], body[46 - 36], body[47 - 36]) = (0x40, 9, 1);
        using var image = new AcpiImage();
        var fadt = image.At(image.Place(AcpiImage.Table("FACP", body)));
        Assert.True(Fadt.TryReadEventInterrupt(fadt, 276, out var interrupt));
        Assert.Equal(0x109u, interrupt);
        Assert.Equal(0x40UL, Fadt.ReadFacs(fadt, 276));
        body[136 - 36] = 2;                                                 // X_FIRMWARE_CTRL's upper half
        Assert.Equal(0x2_0000_0000UL, Fadt.ReadFacs(image.At(image.Place(AcpiImage.Table("FACP", body))), 276));
        Assert.False(Fadt.TryReadEventInterrupt(fadt, 100, out _));         // before the flags
        body[112 - 36 + 2] = 1 << 4;                                        // hardware-reduced
        Assert.False(Fadt.TryReadEventInterrupt(image.At(image.Place(AcpiImage.Table("FACP", body))), 276, out _));
    }

    [Fact]
    public void MpsIntiFlagsThatConformTakeTheBusDefault()
    {
        var conforming = new MpsIntiFlags(0);
        Assert.True(conforming.IsActiveLow(busDefault: true));
        Assert.True(conforming.IsLevelTriggered(busDefault: true));
        Assert.False(new MpsIntiFlags(0b0101).IsActiveLow(busDefault: true));
        Assert.False(new MpsIntiFlags(0b0101).IsLevelTriggered(busDefault: true));
    }

    [Fact]
    public void TheGicEntriesOfAnArmMadtAreRead()
    {
        var body = new ByteWriter()
            .U32(0).U32(0)
            .U8(0xB).U8(80).U16(0).U32(0).U32(0).U32(1).U32(0).U32(23).U64(0)       // GICC: CPU 0, UID 0, enabled
            .U64(0x0801_0000).U64(0).U64(0).U32(25).U64(0).U64(0x8000_0001)         // GICC base, GICV, GICH, VGIC, GICR, MPIDR
            .U8(0).U8(0).U16(0)
            .U8(0xC).U8(24).U16(0).U32(0).U64(0x0800_0000).U32(0).U8(3).Zeros(3)   // GICD, GICv3
            .U8(0xE).U8(16).U8(0).U8(0).U64(0x080A_0000).U32(0xF6_0000)            // GICR range
            .ToArray();
        using var image = new AcpiImage();
        var physical = image.Place(AcpiImage.Table("APIC", body));
        Assert.True(Madt.TryRead(image.At(physical), (uint)(36 + body.Length), out var madt));

        var entries = madt.Entries;
        Assert.True(entries.TryNext(out var gicc));
        Assert.True(gicc.TryReadGicc(out var cpuInterface, out var redistributor, out var mpidr, out var usable));
        Assert.Equal((0x0801_0000UL, 0UL, 0x8000_0001UL, true), (cpuInterface, redistributor, mpidr, usable));
        Assert.False(gicc.TryReadGicd(out _, out _));
        Assert.True(entries.TryNext(out var gicd));
        Assert.True(gicd.TryReadGicd(out var distributor, out var version));
        Assert.Equal((0x0800_0000UL, (byte)3), (distributor, version));
        Assert.True(entries.TryNext(out var gicr));
        Assert.True(gicr.TryReadGicr(out var rangeBase, out var rangeLength));
        Assert.Equal((0x080A_0000UL, 0xF6_0000u), (rangeBase, rangeLength));
        Assert.False(entries.TryNext(out _));
    }

    [Fact]
    public void TheGicMsiEntriesOfAnArmMadtAreRead()
    {
        var body = new ByteWriter()
            .U32(0).U32(0)
            .U8(0xD).U8(24).U16(0).U32(0).U64(0x0802_0000).U32(1).U16(64).U16(80)   // MSI frame, SPIs given: 64 from 80
            .U8(0xD).U8(24).U16(0).U32(1).U64(0x0803_0000).U32(0).U16(9).U16(9)     // MSI frame, MSI_TYPER says
            .U8(0xF).U8(20).U16(0).U32(0).U64(0x0808_0000).U32(0)                   // ITS
            .ToArray();
        using var image = new AcpiImage();
        var physical = image.Place(AcpiImage.Table("APIC", body));
        Assert.True(Madt.TryRead(image.At(physical), (uint)(36 + body.Length), out var madt));

        var entries = madt.Entries;
        Assert.True(entries.TryNext(out var given));
        Assert.True(given.TryReadGicMsiFrame(out var frame, out var spisGiven, out var count, out var first));
        Assert.Equal((0x0802_0000UL, true, (ushort)64, (ushort)80), (frame, spisGiven, count, first));
        Assert.False(given.TryReadGicIts(out _));
        Assert.True(entries.TryNext(out var asked));
        Assert.True(asked.TryReadGicMsiFrame(out frame, out spisGiven, out _, out _));
        Assert.Equal((0x0803_0000UL, false), (frame, spisGiven));
        Assert.True(entries.TryNext(out var its));
        Assert.True(its.TryReadGicIts(out var itsBase));
        Assert.Equal(0x0808_0000UL, itsBase);
        Assert.False(its.TryReadGicMsiFrame(out _, out _, out _, out _));
        Assert.False(entries.TryNext(out _));
    }

    [Fact]
    public void TheGtdtGivesTheVirtualTimersInterrupts()
    {
        using var image = new AcpiImage();
        var revision3 = image.Place(AcpiImage.Table("GTDT", GtdtBody(withEl2: true), revision: 3));
        var revision2 = image.Place(AcpiImage.Table("GTDT", GtdtBody(withEl2: false), revision: 2));

        Assert.True(Gtdt.TryReadVirtualTimer(image.At(revision3), 104, el2: false, out var gsiv, out var edge));
        Assert.Equal((27u, false), (gsiv, edge));
        Assert.True(Gtdt.TryReadVirtualTimer(image.At(revision3), 104, el2: true, out gsiv, out edge));
        Assert.Equal((28u, true), (gsiv, edge));
        Assert.True(Gtdt.TryReadVirtualTimer(image.At(revision2), 96, el2: false, out gsiv, out _));
        Assert.Equal(27u, gsiv);
        Assert.False(Gtdt.TryReadVirtualTimer(image.At(revision2), 96, el2: true, out _, out _));
    }

    [Fact]
    public void TheSpcrGivesTheConsoleUartAndItsGicInterrupt()
    {
        using var image = new AcpiImage();
        var gic = image.Place(AcpiImage.Table("SPCR", SpcrBody(interruptType: 1 << 3, gsi: 33), revision: 2));
        var polled = image.Place(AcpiImage.Table("SPCR", SpcrBody(interruptType: 0, gsi: 0), revision: 2));

        Assert.True(Spcr.TryRead(image.At(gic), 80, out var type, out var registers, out var gicInterrupt, out var gsi));
        Assert.Equal(Spcr.InterfacePl011, type);
        Assert.Equal((GenericAddress.SpaceSystemMemory, 0x0900_0000UL), (registers.Space, registers.Address));
        Assert.Equal((true, 33u), (gicInterrupt, gsi));
        Assert.True(Spcr.TryRead(image.At(polled), 80, out _, out _, out gicInterrupt, out _));
        Assert.False(gicInterrupt);
        Assert.False(Spcr.TryRead(image.At(gic), 57, out _, out _, out _, out _));
    }

    // GTDT body after the header: CntControlBase, reserved, then timer (GSIV, flags) pairs.
    private static byte[] GtdtBody(bool withEl2)
    {
        var writer = new ByteWriter()
            .U64(ulong.MaxValue).U32(0)
            .U32(29).U32(0)            // secure EL1
            .U32(30).U32(4)            // non-secure EL1 physical, always-on
            .U32(27).U32(0)            // virtual EL1, level, active high
            .U32(26).U32(0)            // EL2 physical
            .U64(ulong.MaxValue).U32(0).U32(0);
        if (withEl2)
            writer.U32(28).U32(1);     // virtual EL2, edge
        return writer.ToArray();
    }

    // SPCR body after the header: interface type, reserved, the GAS, interrupt type, PC IRQ, GSI, then
    // baud rate and the rest (zeros).
    private static byte[] SpcrBody(byte interruptType, uint gsi) =>
        new ByteWriter()
            .U8(Spcr.InterfacePl011).Zeros(3)
            .U8(0).U8(32).U8(0).U8(3).U64(0x0900_0000)
            .U8(interruptType).U8(0).U32(gsi)
            .Zeros(22)
            .ToArray();

    private static byte[] HpetBody(byte space, ulong address) =>
        new ByteWriter().U32(0x8086_A201).U8(space).U8(64).U8(0).U8(0).U64(address).U8(0).U16(0x80).U8(0).ToArray();

    // The FADT body after the 36-byte header, 240 bytes so the whole table is 276 (ACPI 6).
    [Fact]
    public void ThePm1ControlRegistersComeFromTheExtendedAddressOrThePort()
    {
        const int least = 276;
        using var image = new AcpiImage();
        var body = FadtBody(port: 0x608, length: 4, flags: 0, extendedSpace: 1, extendedAddress: 0);
        BitConverter.GetBytes(0x604u).CopyTo(body, 64 - 36);
        body[89 - 36] = 2;
        var plain = image.Place(AcpiImage.Table("FACP", body));
        Assert.True(Fadt.TryReadControl(image.At(plain), least, false, out var control));
        Assert.Equal((GenericAddress.SpaceSystemIo, 0x604ul), (control.Space, control.Address));
        Assert.False(Fadt.TryReadControl(image.At(plain), least, true, out _));

        body[184 - 36] = GenericAddress.SpaceSystemMemory;
        BitConverter.GetBytes(0xFED0_2000ul).CopyTo(body, 184 - 36 + 4);
        var extended = image.Place(AcpiImage.Table("FACP", body));
        Assert.True(Fadt.TryReadControl(image.At(extended), least, true, out control));
        Assert.Equal((GenericAddress.SpaceSystemMemory, 0xFED0_2000ul), (control.Space, control.Address));

        // Neither a port that is none, nor a hardware-reduced platform, nor a table that ends early.
        BitConverter.GetBytes(0x1_0604u).CopyTo(body, 64 - 36);
        Assert.False(Fadt.TryReadControl(image.At(image.Place(AcpiImage.Table("FACP", body))), least, false, out _));
        Assert.False(Fadt.TryReadControl(image.At(plain), 100, false, out _));
        BitConverter.GetBytes(1u << 20).CopyTo(body, 112 - 36);
        Assert.False(Fadt.TryReadControl(image.At(image.Place(AcpiImage.Table("FACP", body))), least, true, out _));
    }

    /// <summary>#109: both halves of the event registers are behind one address, so they are twice as long as the control register.</summary>
    [Fact]
    public void ThePm1StatusRegistersComeFromTheExtendedAddressOrThePort()
    {
        const int least = 276;
        using var image = new AcpiImage();
        var body = FadtBody(port: 0x608, length: 4, flags: 0, extendedSpace: 1, extendedAddress: 0);
        BitConverter.GetBytes(0x600u).CopyTo(body, 56 - 36);
        body[88 - 36] = 4;
        var plain = image.Place(AcpiImage.Table("FACP", body));
        Assert.True(Fadt.TryReadStatus(image.At(plain), least, false, out var status));
        Assert.Equal((GenericAddress.SpaceSystemIo, 0x600ul), (status.Space, status.Address));
        Assert.False(Fadt.TryReadStatus(image.At(plain), least, true, out _));

        body[160 - 36] = GenericAddress.SpaceSystemMemory;
        BitConverter.GetBytes(0xFED0_1000ul).CopyTo(body, 160 - 36 + 4);
        Assert.True(Fadt.TryReadStatus(image.At(image.Place(AcpiImage.Table("FACP", body))), least, true, out status));
        Assert.Equal((GenericAddress.SpaceSystemMemory, 0xFED0_1000ul), (status.Space, status.Address));

        body[88 - 36] = 2;
        Assert.False(Fadt.TryReadStatus(image.At(image.Place(AcpiImage.Table("FACP", body))), least, false, out _));
    }

    [Fact]
    public void ASleepTypeChangesNothingElseInTheRegister()
    {
        Assert.Equal(0x0001, SleepControl.With(0x3C01, 0, false));
        Assert.Equal(0x1405, SleepControl.With(0x0005, 5, false));
        Assert.Equal(0xFC05, SleepControl.With(0xC005, 7, true));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(7, 5)]
    public void ASleepTypeIsPackedForTheKernel(byte a, byte b)
    {
        var packed = MachineSleepType.Pack(a, b);
        Assert.NotEqual(MachineSleepType.None, packed);
        Assert.True(MachineSleepType.IsValid(packed));
        Assert.Equal((a, b), (MachineSleepType.A(packed), MachineSleepType.B(packed)));
        Assert.True(MachineSleepType.IsValid(MachineSleepType.None));
        Assert.False(MachineSleepType.IsValid(MachineSleepType.Pack(8, b)));
        Assert.False(MachineSleepType.IsValid(packed | 1 << 20));
        Assert.False(MachineSleepType.IsValid(5));
    }

    private static byte[] FadtBody(uint port, byte length, uint flags, byte extendedSpace, ulong extendedAddress)
    {
        var body = new byte[240];
        BitConverter.GetBytes(port).CopyTo(body, 76 - 36);
        body[91 - 36] = length;
        BitConverter.GetBytes(flags).CopyTo(body, 112 - 36);
        body[208 - 36] = extendedSpace;
        body[208 - 36 + 1] = 32;
        BitConverter.GetBytes(extendedAddress).CopyTo(body, 208 - 36 + 4);
        return body;
    }
}
