using DotKernel.AcpiSubsystem;
using DotKernel.AcpiSubsystem.Aml;
using DotKernel.AcpiSubsystem.Devices;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;
using static DotKernel.Tests.Host.Infrastructure.Asl;

namespace DotKernel.Tests.Host;

/// <summary>The devices of the namespace (#65): their ids and resources, the PCI host bridges with their routes, and _OSC.</summary>
public sealed class AcpiDeviceTests
{
    private static readonly byte[] End = [0x79, 0];
    private static readonly EcamWindow[] OneWindow = [new(0xB000_0000, 0, 0, 0xFF)];

    private readonly AmlTestHost _host = new() { Pci = [] };
    private readonly List<string> _log = [];

    private AmlInterpreter? _interpreter;

    private List<FoundDevice> Find(byte[]? madt, EcamWindow[] windows, bool isPc, params byte[][] body)
    {
        _interpreter = new AmlInterpreter(_host);
        Assert.Equal(AmlError.None, _interpreter.Load(Dsdt(body)).Error);
        Assert.Empty(_host.Problems);
        return new DeviceFinder(_interpreter, madt, windows, isPc, _log.Add).Find();
    }

    private List<FoundDevice> Find(params byte[][] body) => Find(null, [], true, body);

    private static byte[] Template(params byte[][] descriptors) => Bytes(Join([.. descriptors, End]));

    private static byte[] Hid(string id) => Named("_HID", Str(id));

    private static byte[] Io(ushort first, byte count) => [0x47, 1, .. BitConverter.GetBytes(first), .. BitConverter.GetBytes(first), 1, count];

    private static byte[] Irq(int line) => [0x22, (byte)(1 << line), (byte)(1 << line >> 8)];

    private static byte[] ExtendedIrq(byte flags, params uint[] lines) =>
        [0x89, (byte)(2 + 4 * lines.Length), 0, flags, (byte)lines.Length, .. lines.SelectMany(BitConverter.GetBytes)];

    private static string Show(Interrupt i) => $"{i.Line} {(i.IsLevel ? "level" : "edge")} {(i.IsActiveLow ? "low" : "high")}{(i.IsShared ? " shared" : "")}{(i.IsIsa ? " isa" : "")}";

    private static string Show(ResourceRange range) => $"{range.First:X}+{range.Count:X}";

    // ---- Resource templates -------------------------------------------------------------------------------------------

    [Fact]
    public void EveryKindOfDescriptorIsRead()
    {
        var read = Resources.Read(Join(
            Io(0x3F8, 8),
            [0x4B, 0x70, 0, 2],
            Irq(4),
            [0x23, 0, 0x0A, 0x18],                                                          // 9 and 11: level, low, shared
            [0x2A, 0x04, 0x00],                                                             // DMA: passed over
            [0x81, 9, 0, 0, 0x00, 0x0A, 0x00, 0x0A, 0, 0, 0x00, 0x02],
            [0x85, 17, 0, 1, 0, 0, 0, 0xE0, 0, 0, 0, 0xE0, 1, 0, 0, 0, 0, 0x10, 0, 0],
            [0x86, 9, 0, 1, 0, 0, 0xD0, 0xFE, 0, 4, 0, 0],
            [0x88, 13, 0, 2, 0x0D, 0, 0, 0, 0x10, 0, 0x1F, 0, 0, 0, 0x10, 0],
            [0x87, 23, 0, 0, 0x0D, 1, .. Words(4, 0, 0x1000_0000, 0x1000_0FFF, 0x4000_0000, 0x1000)],
            [0x87, 23, 0, 0, 0x0C, 1, .. Words(4, 0, 0x2000_0000, 0x2000_0FFF, 0, 0x1000)], // for what is behind it
            [0x8A, 43, 0, 0, 0x0D, 1, .. Words(8, 0, 0x40_0000_0000, 0x40_0000_0FFF, 0, 0x1000)],
            [0x8B, 53, 0, 1, 0x0D, 0, 1, 0, .. Words(8, 0, 0x100, 0x107, 0, 8, 0)],
            ExtendedIrq(0x0D, 0x23, 0x24),
            ExtendedIrq(0x03, 5),
            [0x8C, 32, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 23, 0, 0, 27, 0, 35, 0, 0, 0, 7, 0, 0x2A, 1, .. "\\_SB.GP0"u8],
            End, Io(0x60, 1)));
        Assert.Equal(["3F8+8", "70+2", "100+8"], read.Ports.Select(Show));
        Assert.Equal(["A0000+20000", "E0000000+1000", "FED00000+400", "50000000+1000", "4000000000+1000"], read.Memory.Select(Show));
        Assert.Equal(["10+10"], read.Buses.Select(Show));
        Assert.Equal(["4 edge high isa", "9 level low shared isa", "11 level low shared isa", "35 level low shared", "36 level low shared", "5 edge high"],
            read.Interrupts.Select(Show));
        Assert.Equal([@"7@\_SB.GP0", @"298@\_SB.GP0"], read.Pins);

        static byte[] Words(int width, params ulong[] values) => [.. values.SelectMany(value => BitConverter.GetBytes(value)[..width])];
    }

    [Fact]
    public void DamagedTemplatesEndTheReadingWithoutFailing()
    {
        // Cut anywhere, with any length, and whatever the bytes are.
        var random = new Random(65);
        for (var i = 0; i < 20_000; i++)
        {
            var data = new byte[random.Next(64)];
            random.NextBytes(data);
            if (data.Length > 2)
                (data[0], data[1], data[2]) = ((byte)(0x81 + i % 15), (byte)random.Next(60), 0);
            _ = Resources.Read(data);
        }

        Assert.Equal(["60+1"], Resources.Read([.. Io(0x60, 1), 0x86, 0xFF, 0xFF, 1]).Ports.Select(Show));
        Assert.Empty(Resources.Read([0x86, 2, 0, 1, 1]).Memory);
    }

    [Theory]
    [InlineData(11u, true, true, true, true)]
    [InlineData(3u, false, false, false, true)]
    [InlineData(0x1_0010u, true, false, true, false)]
    public void ATemplateForALinkReadsBackAsItWasMade(uint line, bool isLevel, bool isActiveLow, bool isShared, bool isIsa)
    {
        var interrupt = new Interrupt(line, isLevel, isActiveLow, isShared, isIsa);
        Assert.Equal([Show(interrupt)], Resources.Read(Resources.Template(interrupt)).Interrupts.Select(Show));
    }

    // ---- Devices ------------------------------------------------------------------------------------------------------

    [Fact]
    public void DevicesAreFoundWithIdsAndResources()
    {
        var found = Find(
            Scope(@"\_SB_",
                Device("COM1", Named("_HID", Int(0x0105_D041)), Named("_UID", One), Named("_CRS", Template(Io(0x3F8, 8), Irq(4)))),
                Device("BUS0", Device("DEV0", Hid("ACME0001"), Named("_CID", Package(Str("PNP0C0A"), Int(0x0105_D041), Str("ACME0001"))), Named("_UID", Str("left"))))),
            Device("NOID", Named("_ADR", Zero)));
        Assert.Equal([
            "acpi:PNP0501\nacpi-uid:1\nacpi-path:\\_SB_.COM1",
            "acpi:ACME0001\nacpi:PNP0C0A\nacpi:PNP0501\nacpi-uid:left\nacpi-path:\\_SB_.BUS0.DEV0"], found.Select(device => device.Keys()));
        Assert.Equal(["3F8+8"], found[0].Resources.Ports.Select(Show));
        Assert.Equal(["4 edge high"], found[0].Resources.Interrupts.Select(Show));
    }

    [Fact]
    public void AbsentDisabledAndOwnedDevicesAreLeftOut()
    {
        var found = Find(
            Device("GONE", Hid("ACME0001"), Named("_STA", Zero), Device("BELO", Hid("ACME0002"))),
            Device("OFF0", Hid("ACME0003"), Named("_STA", Int(0x0D)), Device("BELO", Hid("ACME0004"))),
            Device("FAIL", Hid("ACME0005"), Method("_STA", 0, Return(N("NONE")))),
            Device("HPET", Hid("PNP0103")), Device("LNKA", Named("_HID", Int(0x0F0C_D041))), Device("MEM0", Hid("ACME0006"), Named("_CID", Str("PNP0C02"))));
        // Behind one that is only disabled there can be devices.
        Assert.Equal([@"\OFF0.BELO"], found.Select(device => device.Path));
    }

    [Fact]
    public void FirmwareTextCannotAddMatchKeys()
    {
        var found = Find(
            Device("BAD0", Hid("ACME0001"), Named("_CID", Str("X\nbus:pci-host")), Named("_UID", Str("1\nbus:pci-host\r\x01\xFF"))),
            Device("BAD1", Named("_HID", Str("bus:x")), Named("_CID", Int(0))),
            Device("BAD2", Hid("AVERYLONGIDENTIFIER")));
        Assert.Equal(["acpi:ACME0001\nacpi-uid:1_bus_pci-host___\nacpi-path:\\BAD0"], found.Select(device => device.Keys()));
    }

    [Fact]
    public void TheMouseJoinsTheKeyboard()
    {
        var found = Find(
            Device("MOU0", Hid("LEN0001"), Named("_CID", Str("PNP0F13")), Named("_CRS", Template(Irq(12)))),
            Device("KBD0", Hid("PNP0303"), Named("_CRS", Template(Io(0x60, 1), Io(0x64, 1), Irq(1)))),
            Device("MOU1", Hid("PNP0F13"), Named("_CRS", Template(Io(0x23C, 4), Irq(5)))));
        Assert.Equal([@"\KBD0", @"\MOU1"], found.Select(device => device.Path));
        Assert.Equal(["1 edge high", "12 edge high"], found[0].Resources.Interrupts.Select(Show));
        Assert.Equal([@"\MOU0"], Find(Device("MOU0", Hid("PNP0F13"), Named("_CRS", Template(Irq(12))))).Select(device => device.Path));
    }

    [Fact]
    public void IsaInterruptsArriveWhereTheMadtSays()
    {
        byte[] entries = [0, 8, 0, 0, 1, 0, 0, 0, 2, 10, 0, 0, 2, 0, 0, 0, 0, 0, 2, 10, 0, 9, 20, 0, 0, 0, 0x0F, 0, 2, 4, 0, 5];
        var isa = new IsaInterrupts(Table("APIC", 5, "TESTAPIC", new byte[8], entries));
        Assert.Equal("2 edge high", Show(isa.Map(new Interrupt(0, false, false, false, true))));
        Assert.Equal("20 level low shared", Show(isa.Map(new Interrupt(9, false, false, true, true))));
        Assert.Equal("5 level low", Show(isa.Map(new Interrupt(5, true, true, false, true))));
        Assert.Equal("9 edge high", Show(isa.Map(new Interrupt(9, false, false, false, false))));       // a line already
    }

    // ---- PCI host bridges ---------------------------------------------------------------------------------------------

    private static byte[] Bridge(params byte[][] more) => Device("PCI0", [Named("_HID", Int(0x080A_D041)), Named("_CID", Int(0x030A_D041)), .. more]);

    private static byte[] Route(ulong address, ulong pin, byte[] source, ulong index) => Package(Int(address), Int(pin), source, Int(index));

    private static string Show(PciRoute route) => $"{route.Bus}:{route.Device}.{route.Pin} {Show(route.Interrupt)}";

    [Fact]
    public void AHostBridgeGetsItsPartOfTheMcfgsWindow()
    {
        byte[] buses = [0x88, 13, 0, 2, 0x0C, 0, 0, 0, 0x20, 0, 0x2F, 0, 0, 0, 0x10, 0];
        EcamWindow[] windows = [new(0xB000_0000, 0, 0, 0x7F), new(0xC000_0000, 1, 0, 0xFF)];
        var found = Find(null, windows, true, Bridge(Named("_CRS", Template(buses))),
            Device("PCI1", Hid("PNP0A03"), Named("_SEG", One), Named("_BBN", Int(0x80))), Device("PCI2", Hid("PNP0A03"), Named("_SEG", Int(2))));
        Assert.Equal([(0xB000_0000UL, 0x20, 0x2F), (0xC000_0000UL, 0x80, 0xFF)],
            found.Select(device => (device.Window!.BaseAddress, (int)device.Window.FirstBus, (int)device.Window.LastBus)));
        Assert.StartsWith("bus:pci-host\nacpi:PNP0A08\nacpi:PNP0A03\n", found[0].Keys());
        Assert.Contains(@"the PCI host bridge \PCI2 has no configuration window in the MCFG", _log);
    }

    [Fact]
    public void WithoutAHostBridgeTheMcfgIsUsedAlone()
    {
        var found = Find(null, OneWindow, true, Device("COM1", Hid("PNP0501")));
        Assert.Equal(["acpi:PNP0501\nacpi-path:\\COM1", "bus:pci-host\nacpi-path:MCFG.0"], found.Select(device => device.Keys()));
    }

    [Theory]
    [InlineData(true, "low")]
    [InlineData(false, "high")]
    public void RoutesNameLinesOrLinks(bool isPc, string polarity)
    {
        var found = Find(null, OneWindow, isPc, Named("MODE", Zero), Method("_PIC", 1, Store(Arg(0), N("MODE"))),
            Bridge(Method("_PRT", 0, Return(Package(
                Route(0x0001_FFFF, 0, Zero, 16), Route(0x0002_FFFF, 1, N(@"\LNKA"), 0), Route(0x0003_FFFF, 3, N(@"\LNKA"), 1),
                Route(0x0004_FFFF, 0, N(@"\LNKA"), 2), Route(0x0005_FFFF, 0, N(@"\GONE"), 0), Route(0x0006_FFFF, 4, Zero, 17), Route(0x0020_FFFF, 0, Zero, 18))))),
            Device("LNKA", Hid("PNP0C0F"), Named("_CRS", Template(ExtendedIrq(0x09, 20, 21)))));
        Assert.Equal([$"0:1.0 16 level {polarity} shared", "0:2.1 20 level high shared", "0:3.3 21 level high shared"], Assert.Single(found).Routes.Select(Show));
        Assert.Equal(isPc ? 1UL : 0, ((AmlInteger)_interpreter!.Evaluate(@"\MODE").Value!).Value);
    }

    [Fact]
    public void ALinkWithoutALineIsSetToOne()
    {
        // As firmware does it: the line in _CRS is patched from a register that _SRS writes.
        var found = Find(null, OneWindow, true, Named("LINE", Zero),
            Bridge(Named("_PRT", Package(Route(0x0001_FFFF, 0, N(@"\LNKA"), 0), Route(0x0002_FFFF, 0, N(@"\LNKA"), 0), Route(0x0003_FFFF, 0, N(@"\LNKB"), 0)))),
            Device("LNKA", Hid("PNP0C0F"), Named("_PRS", Template([0x23, 0x20, 0x0C, 0x18])),
                Method("_CRS", 0, Named("BUF0", Template([0x23, 0, 0, 0x18])), Op(AmlOp.CreateWordField, N("BUF0"), One, N("MASK")), Store(N("LINE"), N("MASK")), Return(N("BUF0"))),
                Method("_SRS", 1, Op(AmlOp.CreateWordField, Arg(0), One, N("MASK")), Store(N("MASK"), N("LINE")))),
            Device("LNKB", Hid("PNP0C0F"), Named("_STA", Int(0x09)), Named("_CRS", Template()), Named("_PRS", Template(ExtendedIrq(0x0D, 22))), Method("_SRS", 1)));
        Assert.Equal(["0:1.0 11 level low shared", "0:2.0 11 level low shared", "0:3.0 22 level low shared"], Assert.Single(found).Routes.Select(Show));
        Assert.Equal([@"set the interrupt link \LNKA to line 11", @"set the interrupt link \LNKB to line 22"], _log[1..]);
    }

    [Fact]
    public void ABridgesRoutesAreForTheBusBehindIt()
    {
        var bridge = AmlPci.Function(0, 0x10, 0x1C, 2);
        _host.Pci![bridge + 0x0E] = 0x81;
        _host.Pci[bridge + 0x19] = 0x15;
        var found = Find(null, OneWindow, true,
            Bridge(Named("_BBN", Int(0x10)), Device("RP03", Named("_ADR", Int(0x001C_0002)), Named("_PRT", Package(Route(0xFFFF, 0, Zero, 18))))));
        Assert.Equal(["21:0.0 18 level low shared"], Assert.Single(found).Routes.Select(Show));
    }

    // ---- _OSC ---------------------------------------------------------------------------------------------------------

    private string Control(params byte[][] method)
    {
        var found = Find(null, OneWindow, true, Named("ASKS", Zero), Bridge(Method("_OSC", 4, method)));
        Assert.Equal(_log[0].Contains(" hot-plug", StringComparison.Ordinal), Assert.Single(found).HasNativeHotPlug);
        return _log[0][(_log[0].IndexOf(':') + 1)..];
    }

    [Fact]
    public void TheFirmwareHandsOverWhatItOffers()
    {
        // It gives all but hot-plug, and counts how often it was asked: twice with the query flag, then once for good.
        byte[][] method = [
            Op(AmlOp.CreateDWordField, Arg(3), Zero, N("CDW1")), Op(AmlOp.CreateDWordField, Arg(3), Int(8), N("CDW3")),
            Op(AmlOp.Increment, N(@"\ASKS")), Op(AmlOp.And, N("CDW3"), Int(0x1E), N("CDW3")),
            If(Op(AmlOp.LogicalEqual, Op(AmlOp.And, N("CDW1"), One, None), Zero), Op(AmlOp.Add, N(@"\ASKS"), Int(0x10), N(@"\ASKS"))),
            Return(Arg(3))];
        Assert.Equal(" PME AER capability", Control(method));
        Assert.Equal(0x13UL, ((AmlInteger)_interpreter!.Evaluate(@"\ASKS").Value!).Value);
    }

    [Fact]
    public void TheSystemOwnsTheSlotsThatTheFirmwareHandsOver() => Assert.Equal(" hot-plug PME AER capability", Control(Return(Arg(3))));

    [Theory]
    [InlineData(0UL, 0x0FUL)]        // no capability control: the rest is of no use
    [InlineData(4UL, 0x1FUL)]        // an unknown UUID
    [InlineData(2UL, 0x1FUL)]
    public void ARefusalLeavesEverythingWithTheFirmware(ulong errors, ulong offered) => Assert.Equal(" nothing", Control(
        Op(AmlOp.CreateDWordField, Arg(3), Zero, N("CDW1")), Op(AmlOp.CreateDWordField, Arg(3), Int(8), N("CDW3")),
        Op(AmlOp.Or, N("CDW1"), Int(errors), N("CDW1")), Op(AmlOp.And, N("CDW3"), Int(offered), N("CDW3")), Return(Arg(3))));

    [Fact]
    public void FirmwareWithoutOscKeepsEverything()
    {
        Find(null, OneWindow, true, Bridge());
        Assert.EndsWith(": nothing", Assert.Single(_log));
        Assert.Equal(" nothing", ControlAfresh(Return(Bytes(1, 2))));
        Assert.Equal(" nothing", ControlAfresh(Return(N("GONE"))));

        string ControlAfresh(params byte[][] method)
        {
            _log.Clear();
            return Control(method);
        }
    }
}
