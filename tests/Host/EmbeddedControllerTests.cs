using DotKernel.AcpiSubsystem.Aml;
using DotKernel.AcpiSubsystem.EmbeddedControl;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;
using static DotKernel.Tests.Host.Infrastructure.Asl;

namespace DotKernel.Tests.Host;

/// <summary>The Embedded Controller (#64): its protocol, how it is found, the regions behind it and its events, on a simulated one.</summary>
public sealed class EmbeddedControllerTests
{
    private const ulong Second = 1_000_000_000;

    private static readonly byte[] TwoPorts = [0x47, 1, 0x62, 0, 0x62, 0, 0, 1, 0x47, 1, 0x66, 0, 0x66, 0, 0, 1, 0x79, 0];

    private readonly SimulatedController _hardware = new();
    private readonly EmbeddedController _controller;
    private readonly AmlTestHost _host = new();
    private readonly List<string> _log = [];

    public EmbeddedControllerTests() => _controller = new EmbeddedController(_hardware);

    private static byte[] Controller(string name, params byte[][] more) =>
        Device(name, [Named("_HID", Int(0x090C_D041)), Named("_CRS", Bytes(TwoPorts)), .. more]);

    private AmlInterpreter Loaded(params byte[][] body)
    {
        var interpreter = new AmlInterpreter(_host);
        Assert.Equal(AmlError.None, interpreter.Load(Dsdt(body)).Error);
        Assert.Empty(_host.Problems);
        return interpreter;
    }

    private ControllerLocation? Find(byte[]? ecdt, params byte[][] body) => new ControllerFinder(Loaded(body), _log.Add).Find(ecdt);

    private AmlError Read(ulong address, out ulong value, int bytes = 1)
    {
        value = 0;
        return _controller.Access(address, bytes, write: false, ref value);
    }

    // ---- The protocol -------------------------------------------------------------------------------------------------

    [Fact]
    public void BytesAreReadAndWritten()
    {
        _hardware.Memory[0x12] = 0x5A;
        Assert.Equal(AmlError.None, Read(0x12, out var value));
        Assert.Equal(0x5AUL, value);
        ulong word = 0xBEEF;
        Assert.Equal(AmlError.None, _controller.Access(0x20, 2, write: true, ref word));
        Assert.Equal([0xEF, 0xBE], _hardware.Memory[0x20..0x22]);
        Assert.Equal(["c80", "d12", "c81", "d20", "dEF", "c81", "d21", "dBE"], _hardware.Sent);
        Assert.Equal(AmlError.None, Read(0x20, out value, 2));
        Assert.Equal(0xBEEFUL, value);
    }

    [Fact]
    public void AnAccessStaysInThe256Bytes()
    {
        Assert.Equal(AmlError.None, Read(0xFF, out _));
        Assert.Equal(AmlError.RegionLimit, Read(0xFF, out _, 2));
        Assert.Equal(AmlError.RegionLimit, Read(0x100, out _));
        Assert.Equal(AmlError.RegionLimit, Read(ulong.MaxValue, out _));
    }

    [Fact]
    public void ASlowControllerIsWaitedFor()
    {
        _hardware.AnswerTime = Second * 2 / 5;
        _hardware.Memory[1] = 7;
        Assert.Equal(AmlError.None, Read(1, out var value));
        Assert.Equal(7UL, value);
    }

    [Fact]
    public void ALateAnswerIsNotTakenForTheNextOne()
    {
        (_hardware.Memory[1], _hardware.Memory[2]) = (7, 8);
        _hardware.AnswerTime = Second;
        Assert.Equal(AmlError.NoAnswer, Read(1, out _));
        _hardware.Advance(Second);
        _hardware.AnswerTime = 0;
        Assert.Equal(AmlError.None, Read(2, out var value));
        Assert.Equal(8UL, value);
        _hardware.LeaveByte(0x99);
        Assert.Equal(AmlError.None, Read(1, out value));
        Assert.Equal(7UL, value);
    }

    [Fact]
    public void ADeadControllerCostsThreeTimeOutsAndThenARest()
    {
        _hardware.TakeTime = 1000 * Second;
        for (var i = 0; i < EmbeddedController.MostTimeouts; i++)
            Assert.Equal(AmlError.NoAnswer, Read(1, out _));
        Assert.True(_hardware.Now < 2 * Second, $"{_hardware.Now} ns");
        var before = _hardware.Now;
        for (var i = 0; i < 100; i++)
            Assert.Equal(AmlError.NoAnswer, Read(1, out _));
        Assert.False(_controller.TryQuery(out _));
        Assert.True(_hardware.Now - before < Second / 1000);
        // It is tried again after the rest, and one answer clears the count.
        _hardware.TakeTime = 0;
        _hardware.Advance(1000 * Second);
        Assert.Equal(AmlError.None, Read(1, out _));
        Assert.Equal(AmlError.None, Read(1, out _));
    }

    [Fact]
    public void NothingAtTheRegistersFailsAtOnce()
    {
        Assert.True(_controller.IsThere());
        _hardware.IsAbsent = true;
        Assert.False(_controller.IsThere());
        Assert.Equal(AmlError.NoAnswer, Read(1, out _));
        Assert.False(_controller.TryQuery(out _));
        (_hardware.IsAbsent, _hardware.IsRefused) = (false, true);
        Assert.False(_controller.IsThere());
        Assert.Equal(AmlError.NoAnswer, Read(1, out _));
        Assert.True(_hardware.Now < Second / 1000);
    }

    // ---- Finding it ---------------------------------------------------------------------------------------------------

    [Fact]
    public void ItIsFoundByItsIdAndItsPorts()
    {
        var location = Find(null, Scope(@"\_SB_", Device("LPC0", Controller("EC0_"))));
        Assert.Equal(@"\_SB_.LPC0.EC0_", location!.Node!.ToString());
        Assert.Equal((AmlSpace.SystemIo, 0x62UL, AmlSpace.SystemIo, 0x66UL), (location.DataSpace, location.Data, location.ControlSpace, location.Control));
        byte[] fixedPorts = [0x22, 2, 0, 0x4B, 0x30, 1, 1, 0x4B, 0x34, 1, 1, 0x79, 0];
        location = Find(null, Device("EC0_", Named("_HID", Str("ACME0001")), Named("_CID", Package(Str("X"), Str("PNP0C09"))), Named("_CRS", Bytes(fixedPorts))));
        Assert.Equal((0x130UL, 0x134UL), (location!.Data, location.Control));
        Assert.Null(Find(null, Device("DEV0", Named("_HID", Int(0x030A_D041)), Named("_CRS", Bytes(TwoPorts)))));
        Assert.Empty(_log);
    }

    [Fact]
    public void AnAbsentDeviceIsPassedOverAndASecondOneIsNamed()
    {
        var location = Find(null, Controller("EC0_", Named("_STA", Zero)), Controller("EC1_", Named("_STA", Int(15))), Controller("EC2_"));
        Assert.Equal(@"\EC1_", location!.Node!.ToString());
        Assert.Equal([@"a second embedded controller, \EC2_, is not used"], _log);
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 0x47, 1, 0x62, 0, 0x62, 0, 0, 1, 0x79, 0 })]
    [InlineData(new byte[] { 0x47, 1, 0x62, 0, 0x62, 0, 0, 1, 0x47, 1, 0x66 })]
    [InlineData(new byte[] { 0x88, 0xFF, 0xFF, 0x47, 1, 0x62 })]
    [InlineData(new byte[] { 0x88, 0xFF })]
    public void WithoutTwoPortsThereIsNone(byte[] resources)
    {
        Assert.Null(Find(null, Device("EC0_", Named("_HID", Str("PNP0C09")), Named("_CRS", Bytes(resources)))));
        Assert.Single(_log);
    }

    [Fact]
    public void OneThatTheFirmwareUsesTooNeedsTheLock()
    {
        Assert.True(Find(null, Controller("EC0_", Named("_GLK", One)))!.NeedsLock);
        // Also when its _GLK cannot be read, or when only the ECDT gives its registers.
        Assert.True(Find(null, Controller("EC0_", Method("_GLK", 0, Return(N("GONE")))))!.NeedsLock);
        Assert.True(Find(Ecdt(@"\EC0_"), Device("EC0_", Named("_GLK", One)))!.NeedsLock);
        Assert.False(Find(null, Controller("EC0_", Named("_GLK", Zero)))!.NeedsLock);
        Assert.False(Find(null, Controller("EC0_"))!.NeedsLock);
    }

    [Fact]
    public void ACommandWaitsForTheFirmwaresLockAndGivesUp()
    {
        _hardware.Memory[1] = 7;
        _hardware.LockedUntil = Second / 5;
        Assert.Equal(AmlError.None, Read(1, out var value));
        Assert.Equal((7UL, 0), (value, _hardware.LocksHeld));
        _hardware.LockedUntil = ulong.MaxValue;
        Assert.Equal(AmlError.NoAnswer, Read(1, out _));
        _hardware.Events.Enqueue(1);
        Assert.False(_controller.TryQuery(out _));
        Assert.Equal(0, _hardware.LocksHeld);
        Assert.True(_hardware.Now < 2 * Second, $"{_hardware.Now} ns");
    }

    [Fact]
    public void ItsEventHasTheNumberThatTheFirmwareSays()
    {
        Assert.Equal(0x17, Find(null, Controller("EC0_", Named("_GPE", Int(0x17))))!.Event);
        Assert.Null(Find(null, Controller("EC0_"))!.Event);
        Assert.Null(Find(null, Controller("EC0_", Named("_GPE", Package(Zero, One))))!.Event);
        var ecdt = Ecdt("NONE");
        ecdt[64] = 0x23;
        Assert.Equal(0x23, Find(ecdt)!.Event);
    }

    [Fact]
    public void TheEcdtDescribesOneThatTheNamespaceDoesNot()
    {
        var location = Find(Ecdt(@"\EC0_", space: 0, control: 0xFED1_0000_0004, data: 0xFED1_0000_0000), Device("EC0_"));
        Assert.Equal(@"\EC0_", location!.Node!.ToString());
        Assert.Equal((AmlSpace.SystemMemory, 0xFED1_0000_0000UL, 0xFED1_0000_0004UL), (location.DataSpace, location.Data, location.Control));
        Assert.Null(Find(Ecdt("NONE"), Device("EC0_"))!.Node);
        Assert.Null(Find(Ecdt(@"\EC0_"), Device("EC0_", Named("_STA", Zero))));
        // The namespace's own ports win.
        Assert.Equal(0x66UL, Find(Ecdt(@"\EC0_", control: 0x1234), Controller("EC0_"))!.Control);
        Assert.Empty(_log);
        Assert.Null(Find(Ecdt("NONE", control: 0)));
        Assert.Null(Find(Ecdt("NONE", space: 2)));
        Assert.Null(Find(Ecdt("NONE")[..50]));
        Assert.Equal(3, _log.Count);
    }

    private static byte[] Ecdt(string path, byte space = 1, ulong control = 0x66, ulong data = 0x62) => Table(
        "ECDT", 1, "TESTECDT",
        [space, 8, 0, 1], BitConverter.GetBytes(control), [space, 8, 0, 1], BitConverter.GetBytes(data), [0, 0, 0, 0], [0x17], [.. path.Select(c => (byte)c), 0]);

    // ---- Regions and events -------------------------------------------------------------------------------------------

    [Fact]
    public void FieldsReachItOnceRegSaysSo()
    {
        var interpreter = Loaded(
            Named("SEEN", Zero), Named("INIS", Zero),
            Controller("EC0_",
                Region("ERAM", AmlSpace.EmbeddedController, Zero, Int(0xFF)),
                Field("ERAM", 0x01, Skip(0x10 * 8), Entry("TEMP", 16), Entry("FLAG", 1)),
                Method("_REG", 2, If(Op(AmlOp.LogicalEqual, Arg(0), Int(3)), Store(Arg(1), N(@"\SEEN")))),
                Method("_INI", 0, Store(N(@"\SEEN"), N(@"\INIS")))),
            Method("TEST", 0, Store(One, N(@"\EC0_.FLAG")), Return(N(@"\EC0_.TEMP"))));
        (_hardware.Memory[0x10], _hardware.Memory[0x11], _hardware.Memory[0x12]) = (0x34, 0x12, 0x80);
        Assert.Equal(AmlError.NoHandler, interpreter.Evaluate(@"\TEST").Error);
        _host.Controller = _controller;
        interpreter.Controller = interpreter.Find(@"\EC0_");
        interpreter.Initialize();
        Assert.Equal(1UL, ((AmlInteger)interpreter.Evaluate(@"\INIS").Value!).Value);
        Assert.Equal(0x1234UL, ((AmlInteger)interpreter.Evaluate(@"\TEST").Value!).Value);
        Assert.Equal(0x81, _hardware.Memory[0x12]);
        Assert.Empty(_host.Problems);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void AControllerWithoutARegionIsToldToo(bool isUsed, ulong expected)
    {
        var interpreter = Loaded(Named("SEEN", Zero), Controller("EC0_", Method("_REG", 2, Store(Arg(1), N(@"\SEEN")))));
        interpreter.Controller = isUsed ? interpreter.Find(@"\EC0_") : null;
        interpreter.Initialize();
        Assert.Equal(expected, ((AmlInteger)interpreter.Evaluate(@"\SEEN").Value!).Value);
    }

    private ControllerEvents Events(AmlInterpreter interpreter) => new(interpreter, _host, _controller, interpreter.Find(@"\EC0_")!);

    [Fact]
    public void EachEventRunsItsMethod()
    {
        _host.Controller = _controller;
        _hardware.Memory[5] = 0x42;
        var events = Events(Loaded(
            Device("BAT0"),
            Controller("EC0_",
                Region("ERAM", AmlSpace.EmbeddedController, Zero, Int(0xFF)), Field("ERAM", 0x01, Skip(5 * 8), Entry("STAT", 8)),
                Method("_Q0A", 0, Op(AmlOp.Notify, N("BAT0"), N("STAT"))), Method("_QF1", 0, Op(AmlOp.Notify, N("BAT0"), Int(0x80))),
                Method("_Q02", 0, Return(N("GONE"))))));
        events.Handle();
        Assert.Empty(_hardware.Sent);           // nothing pending: it is not even asked
        // 0x33 has no method, and 2's fails; the others still run, in order.
        foreach (byte number in new byte[] { 0x0A, 0x33, 0x02, 0xF1 })
            _hardware.Events.Enqueue(number);
        events.Handle();
        Assert.Equal([@"\BAT0 42", @"\BAT0 80"], _host.Notifications);
        Assert.Equal(AmlError.NotFound, Assert.Single(_host.Problems).Error);
        Assert.Equal(0, _host.Entered);
    }

    [Fact]
    public void EventsWithoutEndLetGoOfTheThread()
    {
        var events = Events(Loaded(Controller("EC0_")));
        for (var i = 0; i < 100; i++)
            _hardware.Events.Enqueue(1);
        events.Handle();
        Assert.Equal(100 - ControllerEvents.MostAtOnce, _hardware.Events.Count);
    }
}
