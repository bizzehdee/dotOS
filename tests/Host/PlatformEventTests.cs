using System.Buffers.Binary;
using DotOS.AcpiSubsystem.Aml;
using DotOS.AcpiSubsystem.Devices;
using DotOS.AcpiSubsystem.Events;
using DotOS.Tests.Host.Infrastructure;
using Xunit;
using static DotOS.Tests.Host.Infrastructure.Asl;

namespace DotOS.Tests.Host;

/// <summary>The events behind the ACPI interrupt (#66), on simulated registers, and what a notification leads to.</summary>
public sealed class PlatformEventTests
{
    private const ulong EventA = 0x600;
    private const ulong ControlA = 0x604;
    private const ulong General0 = 0x620;
    private const ulong General1 = 0x700;
    private const ulong Smi = 0xB2;

    private readonly AmlTestHost _host = new() { Pci = [] };
    private readonly SimulatedRegisters _registers = new();
    private readonly List<string> _log = [];
    private readonly List<string> _done = [];

    private static byte[] Fadt(uint flags = 0, byte enable = 0)
    {
        var table = new byte[276];
        void Port(int at, ulong value) => BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(at), (uint)value);
        Port(48, enable == 0 ? 0 : Smi);
        table[52] = enable;
        Port(56, EventA);
        Port(64, ControlA);
        Port(80, General0);
        Port(84, General1);
        (table[88], table[89], table[92], table[93], table[94]) = (4, 2, 4, 2, 0x40);
        Port(112, flags);
        return table;
    }

    private (PlatformEvents Events, AmlInterpreter Interpreter) Start(byte[] fadt, params byte[][] body)
    {
        var interpreter = new AmlInterpreter(_host);
        Assert.Equal(AmlError.None, interpreter.Load(Dsdt(body)).Error);
        Assert.Empty(_host.Problems);
        var events = new PlatformEvents(interpreter, _host, _registers.Access, FixedHardware.Read(fadt)!, _log.Add)
        {
            Pressed = isPower => _done.Add(isPower ? "power" : "sleep"),
        };
        return (events, interpreter);
    }

    // A method that notifies a device with its number.
    private static byte[] Handler(string name, ulong value) => Method(name, 0, Op(AmlOp.Notify, N(@"\DEV0"), Int(value)));

    private static readonly byte[] Target = Device("DEV0");

    // ---- The FADT -----------------------------------------------------------------------------------------------------

    [Fact]
    public void TheFadtSaysWhereTheRegistersAre()
    {
        var table = Fadt(flags: 1 << 5);
        table[148] = 0;                                                             // X_PM1a_EVT_BLK in memory
        BinaryPrimitives.WriteUInt64LittleEndian(table.AsSpan(152), 0x1_FED0_0000);
        var hardware = FixedHardware.Read(table)!;
        Assert.Equal((AmlSpace.SystemMemory, 0x1_FED0_0000UL, 4), (hardware.EventA.Space, hardware.EventA.Address, hardware.EventA.Bytes));
        Assert.Equal((AmlSpace.SystemIo, ControlA, 2), (hardware.ControlA.Space, hardware.ControlA.Address, hardware.ControlA.Bytes));
        Assert.False(hardware.EventB.Exists);
        Assert.Equal((true, false, 0x40), (hardware.HasPowerButton, hardware.HasSleepButton, hardware.General1Base));
        // An old, short table has ports only.
        Assert.Equal(EventA, FixedHardware.Read(table[..116])!.EventA.Address);
        Assert.Null(FixedHardware.Read(null));
        Assert.Null(FixedHardware.Read(table[..115]));
        Assert.Null(FixedHardware.Read(Fadt(flags: 1 << 20)));
    }

    // ---- Starting -----------------------------------------------------------------------------------------------------

    [Fact]
    public void TheHardwareIsTakenOverOnce()
    {
        _registers.EnablePort = Smi;
        var (events, _) = Start(Fadt(enable: 0xA0));
        Assert.True(events.TryStart());
        Assert.Equal(0xA0, _registers.Bytes[Smi]);
        // Already done, as after a restart of the subsystem.
        _registers.Bytes[Smi] = 0;
        Assert.True(Start(Fadt(enable: 0xA0)).Events.TryStart());
        Assert.Equal(0, _registers.Bytes[Smi]);
    }

    [Fact]
    public void FirmwareThatKeepsTheHardwareIsNotWaitedForWithoutEnd()
    {
        Assert.False(Start(Fadt(enable: 0xA0)).Events.TryStart());
        Assert.True(_host.Now < 10_000_000_000);
    }

    [Fact]
    public void OnlyEventsWithAMethodAreOnAndNoneThatIsForWaking()
    {
        _registers.Bytes[General0 + 2] = 0xFF;                                      // left on by the firmware
        var (events, _) = Start(Fadt(),
            Target,
            Scope(@"\_GPE", Handler("_L01", 1), Handler("_E0A", 2), Handler("_L41", 3), Handler("_L03", 4), Handler("_L04", 5), Handler("_L05", 6),
                Handler("_EFF", 7), Handler("_XYZ", 8), Named("_L07", One)),
            Device("NIC0", Named("_PRW", Package(Int(3), Int(4)))),
            Device("NIC1", Method("_PRW", 0, Return(Package(Int(4), Int(4))))),
            Device("LID0", Named("_HID", Str("PNP0C0D")), Named("_PRW", Package(Int(5), Int(4)))));
        Assert.True(events.TryStart());
        Assert.Equal((0x22, 0x04, 0x02), (_registers.Bytes[General0 + 2], _registers.Bytes[General0 + 3], _registers.Bytes[General1 + 1]));
        Assert.Equal(4, events.Count);
        Assert.Contains("_EFF", Assert.Single(_log), StringComparison.Ordinal);
    }

    // ---- Handling -----------------------------------------------------------------------------------------------------

    [Fact]
    public void AnEdgeIsClearedBeforeItsMethodAndALevelAfterIt()
    {
        var (events, _) = Start(Fadt(), Target, Scope(@"\_GPE", Handler("_L01", 1), Handler("_E02", 2)));
        events.TryStart();
        _registers.Raise(General0, 0x06);
        events.Collect();
        // Both quiet, so that the line can be acknowledged; the level is still to be seen.
        Assert.Equal((0x02, 0x00), (_registers.Bytes[General0], _registers.Bytes[General0 + 2]));
        Assert.Empty(_host.Notifications);
        // An edge meanwhile is not lost.
        _registers.Raise(General0, 0x04);
        events.Run();
        Assert.Equal([@"\DEV0 1", @"\DEV0 2"], _host.Notifications);
        Assert.Equal((0x04, 0x06), (_registers.Bytes[General0], _registers.Bytes[General0 + 2]));
        events.Collect();
        events.Run();
        Assert.Equal(@"\DEV0 2", _host.Notifications[^1]);
        Assert.Equal(3, _host.Notifications.Count);
    }

    [Fact]
    public void EventsThatAreOffAreLeftAlone()
    {
        var (events, _) = Start(Fadt(), Target, Scope(@"\_GPE", Handler("_L01", 1)));
        events.TryStart();
        _registers.Raise(General0, 0x80);
        events.Collect();
        events.Run();
        Assert.Equal(0x80, _registers.Bytes[General0]);
        Assert.Empty(_host.Notifications);
    }

    [Fact]
    public void AFailingMethodDoesNotTurnItsEventOff()
    {
        var (events, _) = Start(Fadt(), Scope(@"\_GPE", Method("_L01", 0, Return(N("GONE")))));
        events.TryStart();
        _registers.Raise(General0, 0x02);
        events.Collect();
        events.Run();
        Assert.Single(_host.Problems);
        Assert.Equal(0x02, _registers.Bytes[General0 + 2]);
    }

    [Fact]
    public void AnEventThatDoesNotStopIsTurnedOff()
    {
        var (events, _) = Start(Fadt());
        events.TryStart();
        var handled = 0;
        Assert.True(events.TryAdd(1, () => handled++));
        for (var i = 0; i < 3 * PlatformEvents.MostInASecond; i++)
        {
            _registers.Raise(General0, 0x02);
            events.Collect();
            events.Run();
        }

        // The simulated clock passes 1 ms each time it is read, so 1,000 take about a second: slower goes on for ever.
        Assert.Equal(3 * PlatformEvents.MostInASecond, handled);
        _host.IsStopped = true;
        for (var i = 0; i < 3 * PlatformEvents.MostInASecond; i++)
        {
            _registers.Raise(General0, 0x02);
            events.Collect();
            events.Run();
        }

        Assert.InRange(handled, 3 * PlatformEvents.MostInASecond, 5 * PlatformEvents.MostInASecond);
        Assert.Equal(0, _registers.Bytes[General0 + 2]);
        Assert.Contains("event 1 does not stop", Assert.Single(_log), StringComparison.Ordinal);
    }

    [Fact]
    public void TheControllersEventIsItsOwn()
    {
        var (events, _) = Start(Fadt(), Target, Scope(@"\_GPE", Handler("_L01", 1)));
        events.TryStart();
        Assert.False(events.TryAdd(1, () => { }));                                  // has a method
        Assert.False(events.TryAdd(0x30, () => { }));                               // in no block
        Assert.True(events.TryAdd(0x47, () => _done.Add("controller")));
        _registers.Raise(General1, 0x80);
        events.Collect();
        events.Run();
        Assert.Equal(["controller"], _done);
    }

    [Fact]
    public void FixedButtonsAreToldOfWhenTheyExist()
    {
        _registers.Raise(EventA + 1, 0x03);                                         // from before
        var (events, _) = Start(Fadt());
        events.TryStart();
        events.Collect();
        Assert.Empty(_done);
        Assert.Equal(0x03, _registers.Bytes[EventA + 3]);
        _registers.Raise(EventA + 1, 0x03);
        events.Collect();
        Assert.Equal(["power", "sleep"], _done);
        events.Collect();
        Assert.Equal(2, _done.Count);

        var (without, _) = Start(Fadt(flags: 1 << 4 | 1 << 5));
        without.TryStart();
        _registers.Raise(EventA + 1, 0x03);
        without.Collect();
        Assert.Equal(2, _done.Count);
        Assert.Equal(0, _registers.Bytes[EventA + 3]);
    }

    /// <summary>#109: what the hardware forgot is set again, and the press that woke the machine does not turn it off.</summary>
    [Fact]
    public void EventsGoOnAfterASleep()
    {
        _registers.EnablePort = Smi;
        var (events, _) = Start(Fadt(enable: 0xA0), Target, Scope(@"\_GPE", Handler("_L01", 1), Handler("_E02", 2)));
        events.TryStart();
        events.Suspend();
        Assert.Equal((0x00, 0x03), (_registers.Bytes[General0 + 2], _registers.Bytes[EventA + 3]));
        _registers.Raise(EventA + 1, 0x03);
        _registers.Raise(General0, 0x02);
        events.Collect();
        events.Run();
        Assert.Empty(_done);
        Assert.Empty(_host.Notifications);

        foreach (var at in _registers.Bytes.Keys.ToArray())
            _registers.Bytes[at] = 0;
        _registers.Raise(EventA + 1, 0x01);
        _registers.Raise(General0, 0x02);
        Assert.True(events.TryResume());
        Assert.Equal((0xA0, 0x06, 0x03), (_registers.Bytes[Smi], _registers.Bytes[General0 + 2], _registers.Bytes[EventA + 3]));
        events.Collect();
        events.Run();
        Assert.Empty(_done);
        Assert.Equal([@"\DEV0 1"], _host.Notifications);
        _registers.Raise(EventA + 1, 0x01);
        events.Collect();
        Assert.Equal(["power"], _done);
    }

    [Fact]
    public void AFirmwareThatWaitsForTheLockIsTold()
    {
        var (events, _) = Start(Fadt());
        _registers.Bytes[ControlA] = 0x01;
        events.TellLockGiven();
        Assert.Equal(0x05, _registers.Bytes[ControlA]);
    }

    [Fact]
    public void TheInterpretersGlobalLockIsAlsoTheFirmwares()
    {
        byte[][] body =
        [
            Method("HOLD", 0, Op(AmlOp.Acquire, N(@"\_GL_"), [0xFF, 0xFF]), Op(AmlOp.Acquire, N(@"\_GL_"), [0xFF, 0xFF]), Op(AmlOp.Release, N(@"\_GL_")),
                Op(AmlOp.Release, N(@"\_GL_")), Return(One)),
            Method("KEEP", 0, Op(AmlOp.Acquire, N(@"\_GL_"), [0xFF, 0xFF]), Return(One)),
            Method("SHRT", 0, Return(Op(AmlOp.Acquire, N(@"\_GL_"), [0x05, 0x00]))),
        ];
        var (_, interpreter) = Start(Fadt(), body);
        _host.LockedFor = 3;
        Assert.Equal(AmlError.None, interpreter.Evaluate(@"\HOLD").Error);
        Assert.Equal((1, 0), (_host.LocksTaken, _host.LocksHeld));
        // One that a method keeps is given back when it ends.
        interpreter.Evaluate(@"\KEEP");
        Assert.Equal((2, 0), (_host.LocksTaken, _host.LocksHeld));
        // The time-out counts: true means that it was not had.
        _host.LockedFor = int.MaxValue;
        Assert.NotEqual(0UL, Assert.IsType<AmlInteger>(interpreter.Evaluate(@"\SHRT").Value).Value);
        Assert.Equal((2, 0), (_host.LocksTaken, _host.LocksHeld));
    }

    // ---- What a notification leads to ---------------------------------------------------------------------------------

    // A host bridge with a root port at 0:3, whose bus is 1, and a slot behind it.
    private static readonly byte[] Bridge = Device("PCI0", Named("_HID", Str("PNP0A08")),
        Device("RP03", Named("_ADR", Int(0x0003_0000)),
            Device("SLOT", Named("_ADR", Zero), Method("_EJ0", 1, Store(Arg(0), N(@"\EJEC"))), Method("_OST", 3, Store(Arg(1), N(@"\TOLD"))))),
        Device("DEV5", Named("_ADR", Int(0x0005_0000))),
        Device("LPC0", Named("_ADR", Int(0x001F_0000)), Device("BAT0", Named("_HID", Str("PNP0C0A")))));

    private static readonly byte[] Names = Join(Named("EJEC", Zero), Named("TOLD", Ones), Named("DCKD", Ones));

    private (NotificationRouter Router, FakeDevices Devices, AmlInterpreter Interpreter) Route(params byte[][] body)
    {
        _host.Pci![AmlPci.Function(0, 0, 3, 0) + 0x0E] = 1;
        _host.Pci[AmlPci.Function(0, 0, 3, 0) + 0x19] = 1;
        var interpreter = new AmlInterpreter(_host);
        Assert.Equal(AmlError.None, interpreter.Load(Dsdt([Names, .. body])).Error);
        Assert.Empty(_host.Problems);
        var finder = new DeviceFinder(interpreter, null, [new(0xB000_0000, 0, 0, 0xFF)], true, _ => { });
        return (new NotificationRouter(interpreter, finder.Find, _log.Add), new FakeDevices(_done), interpreter);
    }

    private static ulong Value(AmlInterpreter interpreter, string name) => Assert.IsType<AmlInteger>(interpreter.Evaluate(name).Value).Value;

    private void Send(NotificationRouter router, IDeviceEvents devices, AmlInterpreter interpreter, string path, ulong value) =>
        router.Route(new Notice(interpreter.Find(path), string.Empty, value), devices);

    [Fact]
    public void OtherNotificationsGoToTheDevicesDriver()
    {
        var (router, devices, interpreter) = Route(Bridge);
        Send(router, devices, interpreter, @"\PCI0.LPC0.BAT0", 0x80);
        router.Route(new Notice(null, "acpi-path:button", 0x80), devices);
        Send(router, devices, interpreter, @"\PCI0.DEV5", 0x80);                     // Device has it under another name
        Assert.Equal([@"notify acpi-path:\PCI0.LPC0.BAT0 80", "notify acpi-path:button 80"], _done);
    }

    [Fact]
    public void ADeviceCheckLooksAtTheSlotAndABusCheckAtThoseBelow()
    {
        var (router, devices, interpreter) = Route(Bridge);
        Send(router, devices, interpreter, @"\PCI0.RP03.SLOT", 1);
        Assert.Equal([@"check acpi-path:\PCI0 1:0"], _done);
        Assert.Equal(0UL, Value(interpreter, @"\TOLD"));
        _done.Clear();
        Send(router, devices, interpreter, @"\PCI0.RP03", 0);
        Assert.Equal([@"check acpi-path:\PCI0 0:3", @"check acpi-path:\PCI0 1:0"], _done);
        _done.Clear();
        Send(router, devices, interpreter, @"\PCI0", 0);
        Assert.Equal([@"check acpi-path:\PCI0 0:3", @"check acpi-path:\PCI0 0:5", @"check acpi-path:\PCI0 0:31", @"check acpi-path:\PCI0 1:0"], _done);
    }

    [Fact]
    public void ACardIsEjectedOnceNobodyUsesIt()
    {
        var (router, devices, interpreter) = Route(Bridge);
        devices.LetsGo = false;
        Send(router, devices, interpreter, @"\PCI0.RP03.SLOT", 3);
        Assert.Equal((0UL, 1UL), (Value(interpreter, @"\EJEC"), Value(interpreter, @"\TOLD")));
        devices.LetsGo = true;
        Send(router, devices, interpreter, @"\PCI0.RP03.SLOT", 3);
        Assert.Equal((1UL, 0UL), (Value(interpreter, @"\EJEC"), Value(interpreter, @"\TOLD")));
        Assert.Equal([@"eject acpi-path:\PCI0 1:0", @"eject acpi-path:\PCI0 1:0"], _done);
    }

    [Fact]
    public void DevicesThatComeAndGoAreReportedAndRemoved()
    {
        var (router, devices, interpreter) = Route(Bridge, Named("HERE", Zero),
            Device("NEW0", Named("_HID", Str("ACME0001")), Method("_STA", 0, Return(N(@"\HERE")))));
        interpreter.Find(@"\HERE")!.Object = new AmlInteger(0x0F);
        Send(router, devices, interpreter, @"\NEW0", 1);
        Assert.Equal([@"report \PCI0 \NEW0 \PCI0.LPC0.BAT0"], _done);
        _done.Clear();
        interpreter.Find(@"\HERE")!.Object = new AmlInteger(0);
        Send(router, devices, interpreter, @"\NEW0", 1);
        Assert.Equal([@"gone acpi-path:\NEW0", @"report \PCI0 \PCI0.LPC0.BAT0"], _done);
    }

    [Fact]
    public void ADockTakesItsDevicesWithIt()
    {
        var (router, devices, interpreter) = Route(
            Device("DOCK", Named("_HID", Str("ACME0001")), Method("_DCK", 1, Store(Arg(0), N(@"\DCKD")), Return(One)), Method("_EJ0", 1, Store(Arg(0), N(@"\EJEC"))),
                Device("KBD0", Named("_HID", Str("ACME0002")))),
            Device("BAT1", Named("_HID", Str("PNP0C0A")), Named("_EJD", Str(@"\DOCK"))),
            Device("BAT0", Named("_HID", Str("PNP0C0A"))));
        Send(router, devices, interpreter, @"\DOCK", 1);
        Assert.Equal(1UL, Value(interpreter, @"\DCKD"));
        _done.Clear();
        Send(router, devices, interpreter, @"\DOCK", 3);
        Assert.Equal([@"eject acpi-path:\DOCK.KBD0", @"eject acpi-path:\BAT1", @"eject acpi-path:\DOCK"], _done);
        Assert.Equal((0UL, 1UL), (Value(interpreter, @"\DCKD"), Value(interpreter, @"\EJEC")));
    }

    [Fact]
    public void ADockThatRefusesBringsNothing()
    {
        var (router, devices, interpreter) = Route(Device("DOCK", Named("_HID", Str("ACME0001")), Method("_DCK", 1, Return(Zero))));
        Send(router, devices, interpreter, @"\DOCK", 1);
        Assert.Empty(_done);
    }

    [Fact]
    public void TooManyNotificationsAreDropped()
    {
        var waiting = new Notifications();
        for (var i = 0; i < 2 * Notifications.Most; i++)
            waiting.Add(new Notice(null, "x", (ulong)i));
        for (var i = 0; i < Notifications.Most; i++)
        {
            Assert.True(waiting.TryTake(out var notice));
            Assert.Equal((ulong)i, notice.Value);
        }

        Assert.False(waiting.TryTake(out _));
    }

    private sealed class FakeDevices(List<string> done) : IDeviceEvents
    {
        public bool LetsGo { get; set; } = true;

        public void Report(List<FoundDevice> found) => done.Add("report " + string.Join(' ', found.Select(device => device.Path)));

        public void Notify(string name, ulong value) => done.Add($"notify {name} {value:X}");

        public void CheckSlot(string bridge, uint bus, uint device) => done.Add($"check {bridge} {bus}:{device}");

        public bool EjectSlot(string bridge, uint bus, uint device)
        {
            done.Add($"eject {bridge} {bus}:{device}");
            return LetsGo;
        }

        public bool Eject(string name, bool surprise)
        {
            done.Add((surprise ? "gone " : "eject ") + name);
            return LetsGo;
        }
    }

    /// <summary>Ports where a one written to a status byte clears it, as the hardware's do.</summary>
    private sealed class SimulatedRegisters
    {
        private static readonly ulong[] s_status = [EventA, EventA + 1, General0, General0 + 1, General1];

        public Dictionary<ulong, int> Bytes { get; } = new(Enumerable.Range(0, 0x800).Select(at => KeyValuePair.Create((ulong)at, 0)));

        /// <summary>A write here sets SCI_EN; 0 for none.</summary>
        public ulong EnablePort { get; set; }

        public void Raise(ulong status, int bits) => Bytes[status] |= bits;

        public AmlAccess Access(AmlSpace space, ulong address, int bytes, bool write, ref ulong value)
        {
            Assert.Equal(AmlSpace.SystemIo, space);
            if (!write)
                value = 0;
            for (var i = 0; i < bytes; i++)
            {
                var at = address + (ulong)i;
                var one = (int)(value >> (8 * i)) & 0xFF;
                if (!write)
                    value |= (ulong)Bytes[at] << (8 * i);
                else
                    Bytes[at] = s_status.Contains(at) ? Bytes[at] & ~one : one;
                if (write && at == EnablePort)
                    Bytes[ControlA] |= 1;
            }

            return AmlAccess.Done;
        }
    }
}
