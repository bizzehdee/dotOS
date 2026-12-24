using DotKernel.Abi;
using DotKernel.AcpiSubsystem.Aml;
using DotKernel.AcpiSubsystem.Devices;
using DotKernel.Interfaces;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;
using static DotKernel.Tests.Host.Infrastructure.Asl;

namespace DotKernel.Tests.Host;

/// <summary>What a device's driver may ask the firmware for (#67), and the fans of thermal zones.</summary>
public sealed class AcpiObjectTests
{
    private const uint Unknown = AcpiObjects.Unknown;

    private readonly AmlTestHost _host = new();
    private readonly List<string> _log = [];

    private AmlInterpreter Load(params byte[][] body)
    {
        var interpreter = new AmlInterpreter(_host);
        Assert.Equal(AmlError.None, interpreter.Load(Dsdt(body)).Error);
        Assert.Empty(_host.Problems);
        return interpreter;
    }

    // ---- Values -------------------------------------------------------------------------------------------------------

    [Fact]
    public void OnlyTheNamedObjectsOfTheDeviceItselfAreRead()
    {
        var interpreter = Load(
            Named("_LID", One),
            Device("DEV0", Method("_STA", 0, Return(Int(0x1F))), Named("_TMP", Int(3000)), Named("_AC9", Int(3100)), Named("_PSR", Str("on")),
                Method("_CRT", 0, Return(N("NONE"))), Method("_EJ0", 1, Store(One, Debug))));
        var node = interpreter.Find("DEV0")!;
        var objects = new DeviceObjects(interpreter);
        Assert.Equal((Status.Ok, 0x1FUL), (objects.Read(node, AcpiValue.Status, 0, out var value), value));
        Assert.Equal((Status.Ok, 3000UL), (objects.Read(node, AcpiValue.Temperature, 0, out value), value));
        Assert.Equal((Status.Ok, 3100UL), (objects.Read(node, AcpiValue.FanLimit, 9, out value), value));
        Assert.Equal(Status.NotFound, objects.Read(node, AcpiValue.FanLimit, 8, out _));
        // Another device's, though a search from here would find it.
        Assert.Equal(Status.NotFound, objects.Read(node, AcpiValue.LidOpen, 0, out _));
        Assert.Equal(Status.WrongType, objects.Read(node, AcpiValue.AcOnline, 0, out _));
        Assert.Equal(Status.WrongType, objects.Read(node, AcpiValue.CriticalLimit, 0, out _));
        Assert.Equal(Status.InvalidArgument, objects.Read(node, AcpiValue.FanLimit, 10, out _));
        Assert.Equal(Status.InvalidArgument, objects.Read(node, AcpiValue.Temperature, 1, out _));
        for (var what = 0; what <= byte.MaxValue; what++)
        {
            if (!Enum.IsDefined((AcpiValue)what) || what == 0)
                Assert.Equal(Status.InvalidArgument, objects.Read(node, (AcpiValue)what, 0, out _));
        }

        Assert.Empty(_host.Output);
        Assert.True(DeviceObjects.Has(node));
        Assert.False(DeviceObjects.Has(Load(Device("DEV0", Named("_STA", One))).Find("DEV0")!));
    }

    [Fact]
    public void AHandleMeansOneDeviceAndTheSameAfterARestart()
    {
        FoundDevice Make(string path) => new(path, [], null, new Resources());
        var (one, two) = (Make(@"\_SB_.BAT0"), Make(@"\_SB_.BAT1"));
        Assert.Equal(one.Badge, Make(@"\_SB_.BAT0").Badge);
        Assert.Same(two, FoundDevice.WithBadge([one, two], two.Badge));
        Assert.Null(FoundDevice.WithBadge([one], two.Badge));
        Assert.Null(FoundDevice.WithBadge([one, Make(@"\_SB_.BAT0")], one.Badge));
    }

    [Fact]
    public void ThermalZonesAreFound()
    {
        var interpreter = Load(Scope(@"\_TZ", Block(AmlOp.ThermalZone, N("THM0"), Named("_TMP", Int(3000)))));
        var found = Assert.Single(new DeviceFinder(interpreter, null, [], true, _log.Add).Find());
        Assert.Equal("bus:thermal-zone\nacpi-path:\\_TZ_.THM0", found.Keys());
        Assert.NotNull(found.Node);
    }

    // ---- Batteries ----------------------------------------------------------------------------------------------------

    private static byte[] Bif(params byte[][] first) => Package([.. first, .. Enumerable.Repeat(One, 9 - first.Length), Str("Old "), Str("S1"), Str("LION"), Str("OEM")]);

    private static byte[] Bix(params byte[][] first) => Package([.. first, .. Enumerable.Repeat(One, 16 - first.Length), Str("New"), Str("S2"), Str("LiP"), Str("Ma\nker")]);

    [Fact]
    public void ABatterysStateMayComeFromFields()
    {
        _host.Memory[0x10] = 0x34;
        _host.Memory[0x11] = 0x12;
        var interpreter = Load(Region("RAM0", AmlSpace.SystemMemory, Int(0), Int(0x100)), Field("RAM0", 1, Skip(0x80), Entry("RATE", 16)),
            Device("BAT0", Method("_BST", 0, Return(Package(Int(2), N("RATE"), Int(uint.MaxValue), Int(0x1_0000_0000))))));
        var status = new DeviceObjects(interpreter).BatteryStatus(interpreter.Find("BAT0")!, out var state, out var rate, out var charge, out var voltage);
        Assert.Equal((Status.Ok, 2u, 0x1234u, Unknown, Unknown), (status, state, rate, charge, voltage));
    }

    [Fact]
    public void NonsenseIsNoBattery()
    {
        foreach (var broken in new[] { Package(One, One, One), Int(5), Package(Str("x"), One, One, One) })
        {
            var interpreter = Load(Device("BAT0", Method("_BST", 0, Return(broken)), Named("_BIF", broken)));
            var objects = new DeviceObjects(interpreter);
            Assert.Equal(Status.WrongType, objects.BatteryStatus(interpreter.Find("BAT0")!, out _, out _, out _, out _));
            Assert.Equal(Status.WrongType, objects.BatteryInformation(interpreter.Find("BAT0")!, out _, out _, out _, out _, out _, out _, out _, out _, out _));
        }

        var none = Load(Device("BAT0"));
        Assert.Equal(Status.NotFound, new DeviceObjects(none).BatteryStatus(none.Find("BAT0")!, out _, out _, out _, out _));
        Assert.Equal(Status.NotFound, new DeviceObjects(none).BatteryInformation(none.Find("BAT0")!, out _, out _, out _, out _, out _, out _, out _, out _, out _));
    }

    private string Describe(params byte[][] body)
    {
        var interpreter = Load(Device("BAT0", body));
        var status = new DeviceObjects(interpreter).BatteryInformation(interpreter.Find("BAT0")!, out var unit, out var design, out var full, out var warning,
            out var low, out var cycles, out var model, out var type, out var maker);
        return $"{status} {unit} {design} {full} {warning} {low} {(cycles == Unknown ? "?" : cycles)} '{model}' '{type}' '{maker}'";
    }

    [Fact]
    public void TheNewerDescriptionCountsUnlessItFails()
    {
        // The order in ACPI 6.x's tables of _BIF and _BIX; the serial number is in neither answer.
        var older = Named("_BIF", Bif(Int(1), Int(20), Int(30), Int(1), Int(11), Int(50), Int(60)));
        var newer = Named("_BIX", Bix(Int(0), Int(0), Int(21), Int(31), Int(1), Int(12), Int(51), Int(61), Int(71)));
        Assert.Equal("Ok 1 20 30 50 60 ? 'Old' 'LION' 'OEM'", Describe(older));
        Assert.Equal("Ok 0 21 31 51 61 71 'New' 'LiP' 'Ma?ker'", Describe(older, newer));
        Assert.Equal("Ok 1 20 30 50 60 ? 'Old' 'LION' 'OEM'", Describe(older, Method("_BIX", 0, Return(N("NONE")))));
    }

    // ---- Fans ---------------------------------------------------------------------------------------------------------

    private static byte[] Power(string name) =>
        Block(AmlOp.PowerResource, N(name), [0, 0, 0], Method("_ON", 0, Store(Str(name + " on"), Debug)), Method("_OFF", 0, Store(Str(name + " off"), Debug)));

    private static byte[] Zone(string name, params byte[][] lists) => Block(AmlOp.ThermalZone, [N(name), .. lists]);

    private List<string> Want(Fans fans, AmlNode zone, byte level, bool on, Status expected = Status.Ok)
    {
        _host.Output.Clear();
        Assert.Equal(expected, fans.Want(zone, level, on));
        return [.. _host.Output.Select(line => line.Trim('"'))];
    }

    [Fact]
    public void AFanRunsWhileAnyZoneWantsIt()
    {
        var interpreter = Load(
            Power("PWR0"), Power("PWR1"), Power("PWR2"),
            Device("FAN0", Named("_PR0", Package(N("PWR0"), N("PWR1"))), Method("_PS0", 0, Store(Str("FAN0 on"), Debug)), Method("_PS3", 0, Store(Str("FAN0 off"), Debug))),
            Device("FAN1", Named("_PR0", Package(N("PWR1"), N("PWR2")))),
            Device("DISK", Named("_PR0", Package(N("PWR2")))),
            Zone("THM0", Named("_AL0", Package(N("FAN0"), N("FAN1"))), Named("_AL1", Package(N("FAN0")))),
            Zone("THM1", Named("_AL0", Package(N("FAN0")))));
        var fans = new Fans(interpreter, _log.Add);
        var (one, two) = (interpreter.Find("THM0")!, interpreter.Find("THM1")!);

        // What it did before is not known, so the first request always counts.
        Assert.Equal(["FAN0 off", "PWR0 off"], Want(fans, one, 1, false));
        Assert.Equal(["PWR0 on", "PWR1 on", "FAN0 on"], Want(fans, one, 1, true));
        Assert.Empty(Want(fans, one, 1, true));
        Assert.Equal(["PWR1 on", "PWR2 on"], Want(fans, one, 0, true));
        Assert.Empty(Want(fans, two, 0, true));
        // FAN0 is still wanted. PWR1 is FAN0's too, and PWR2 the disk's, which is no fan of ours.
        Assert.Empty(Want(fans, one, 0, false));
        Assert.Empty(Want(fans, one, 1, false));
        Assert.Equal(["FAN0 off", "PWR1 off", "PWR0 off"], Want(fans, two, 0, false));
        Want(fans, one, 2, true, Status.NotFound);
        Want(fans, one, 10, true, Status.InvalidArgument);
    }

    [Fact]
    public void AFanThatFailsIsTriedAgain()
    {
        var interpreter = Load(Device("FAN0", Method("_PS0", 0, Store(Str("tried"), Debug), Return(N("NONE")))), Zone("THM0", Named("_AL0", Package(N("FAN0"), N("GONE")))));
        var fans = new Fans(interpreter, _log.Add);
        for (var i = 0; i < 2; i++)
            Assert.Equal(["tried"], Want(fans, interpreter.Find("THM0")!, 0, true, Status.WrongType));
    }
}
