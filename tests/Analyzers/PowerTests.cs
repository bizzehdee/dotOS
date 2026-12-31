using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.PowerSubsystem;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>When the Power subsystem (#79) has the machine stopped: by whom, by which button and temperature, and only once.</summary>
public sealed class PowerTests
{
    private readonly List<PowerRequest> _stops = [];
    private readonly Dictionary<string, FakeDevice> _devices = [];
    private readonly List<string> _lines = [];
    private readonly List<(uint, CpuRequest)> _asked = [];
    private readonly List<PowerProfile> _kept = [];
    private Status _keeps;
    private int _profileChanges;
    private int _suspensions;
    private ulong _now;
    private readonly PowerService _power;
    private readonly FirmwareWatcher _watcher;

    public PowerTests()
    {
        _power = new PowerService(_stops.Add, (cpu, request) => _asked.Add((cpu, request)), () => _now, profile =>
        {
            _kept.Add(profile);
            return _keeps;
        }, () => _profileChanges++, () => _suspensions++);
        _watcher = new FirmwareWatcher(_power, Open, Device, Device, () => default, session => Device(session).IsOpen = false, _lines.Add);
    }

    [Fact]
    public void OnlyAnAdminMayAskAndOnlyForWhatThereIs()
    {
        Assert.Equal(Status.MissingRights, Ask(0, PowerRequest.TurnOff));
        Assert.Equal(Status.MissingRights, Ask(~ServiceRoles.Admin, PowerRequest.TurnOff));
        Assert.Equal(Status.InvalidArgument, Ask(ServiceRoles.Admin, PowerRequest.None));
        Assert.Equal(Status.InvalidArgument, Ask(ServiceRoles.Admin, (PowerRequest)3));
        Assert.Empty(_stops);
        Assert.Equal(Status.Ok, Ask(ServiceRoles.Admin, PowerRequest.Restart));
        // The first counts.
        Assert.Equal(Status.AlreadyExists, Ask(ServiceRoles.Admin, PowerRequest.TurnOff));
        _power.ButtonPressed();
        Assert.Equal([PowerRequest.Restart], _stops);
    }

    /// <summary>#109: one at a time, answered by Init alone, and never while the machine stops.</summary>
    [Fact]
    public void ASuspensionIsAskedForAndAnsweredOnce()
    {
        string by = "";
        Assert.Equal(Status.MissingRights, As(0, _power.Suspend));
        Assert.Equal(Status.MissingRights, As(0, () => _power.SuspendAnswer(out by)));
        Assert.Equal(Status.TimedOut, As(ServiceRoles.Admin, () => _power.SuspendAnswer(out by)));
        Assert.Equal(Status.Ok, As(ServiceRoles.Admin, _power.Suspend));
        Assert.Equal(Status.WouldBlock, As(ServiceRoles.Admin, _power.Suspend));
        Assert.Equal(Status.WouldBlock, As(ServiceRoles.Admin, () => _power.SuspendAnswer(out by)));
        Assert.Equal(1, _suspensions);
        Assert.Equal(Status.MissingRights, As(ServiceRoles.Admin, () => _power.SuspendDone(Status.Ok, "")));
        Assert.Equal(Status.Ok, As(IPower.InitBadge, () => _power.SuspendDone(Status.DeviceError, "the driver ahci")));
        Assert.Equal(Status.NotFound, As(IPower.InitBadge, () => _power.SuspendDone(Status.Ok, "")));
        Assert.Equal((Status.DeviceError, "the driver ahci"), (As(ServiceRoles.Admin, () => _power.SuspendAnswer(out by)), by));
        Assert.Equal(Status.TimedOut, As(ServiceRoles.Admin, () => _power.SuspendAnswer(out by)));
        Assert.Equal(Status.Ok, As(ServiceRoles.Admin, _power.Suspend));
        Assert.Equal(Status.Ok, Ask(ServiceRoles.Admin, PowerRequest.TurnOff));
        Assert.Equal(Status.AlreadyExists, As(ServiceRoles.Admin, _power.Suspend));
    }

    [Fact]
    public void AProfileIsKeptAndInitIsToldOnceForEachChange()
    {
        Assert.Equal(Status.MissingRights, As(0, () => _power.SetProfile(PowerProfile.Saver)));
        Assert.Equal(Status.MissingRights, As(IPower.InitBadge, () => _power.SetProfile(PowerProfile.Saver)));
        Assert.Equal(Status.InvalidArgument, As(ServiceRoles.Admin, () => _power.SetProfile((PowerProfile)3)));
        Assert.Equal(Status.MissingRights, As(0, () => _power.GetProfile(out _)));
        Assert.Equal((PowerProfile.Balanced, 0), (Now(IPower.InitBadge), _profileChanges));

        Assert.Equal(Status.Ok, As(ServiceRoles.Admin, () => _power.SetProfile(PowerProfile.Saver)));
        // The settings then say so too.
        _power.UseProfile(PowerProfile.Saver);
        Assert.Equal((PowerProfile.Saver, 1), (Now(IPower.InitBadge), _profileChanges));
        // One that cannot be kept holds all the same.
        _keeps = Status.NoSpace;
        Assert.Equal(Status.NoSpace, As(ServiceRoles.Admin, () => _power.SetProfile(PowerProfile.Performance)));
        Assert.Equal((PowerProfile.Performance, 2), (Now(ServiceRoles.Admin), _profileChanges));
        Assert.Equal([PowerProfile.Saver, PowerProfile.Performance], _kept);

        PowerProfile Now(ulong badge)
        {
            var profile = PowerProfile.Balanced;
            Assert.Equal(Status.Ok, As(badge, () => _power.GetProfile(out profile)));
            return profile;
        }
    }

    [Fact]
    public void ACpuIsAskedAboutOneAtATimeAndOnlyInitAnswers()
    {
        const uint cpu = 63;
        Assert.Equal(Status.MissingRights, As(0, () => _power.AskCpu(cpu, CpuRequest.Look)));
        Assert.Equal(Status.InvalidArgument, As(ServiceRoles.Admin, () => _power.AskCpu(cpu, (CpuRequest)3)));
        Assert.Equal(Status.NotFound, As(ServiceRoles.Admin, () => _power.AskCpu(64, CpuRequest.Look)));
        Assert.Equal(Status.TimedOut, Answer());
        Assert.Empty(_asked);

        Assert.Equal(Status.Ok, As(ServiceRoles.Admin, () => _power.AskCpu(cpu, CpuRequest.TakeOffline)));
        Assert.Equal([(cpu, CpuRequest.TakeOffline)], _asked);
        Assert.Equal(Status.WouldBlock, As(ServiceRoles.Admin, () => _power.AskCpu(1, CpuRequest.Look)));
        Assert.Equal(Status.WouldBlock, Answer());
        Assert.Equal(Status.MissingRights, As(ServiceRoles.Admin, () => _power.CpuDone(Status.Ok, true)));
        Assert.Equal(Status.Ok, As(IPower.InitBadge, () => _power.CpuDone(Status.AlreadyExists, false)));
        Assert.Equal(Status.NotFound, As(IPower.InitBadge, () => _power.CpuDone(Status.Ok, true)));
        Assert.Equal(Status.MissingRights, As(IPower.InitBadge, () => _power.CpuAnswer(out _)));
        Assert.Equal(Status.AlreadyExists, Answer());
        Assert.Equal(Status.TimedOut, Answer());

        // One that Init never answers is in the way for a while only.
        Assert.Equal(Status.Ok, As(ServiceRoles.Admin, () => _power.AskCpu(1, CpuRequest.Look)));
        _now += 16_000_000_000;
        Assert.Equal(Status.Ok, As(ServiceRoles.Admin, () => _power.AskCpu(2, CpuRequest.Look)));

        Status Answer() => As(ServiceRoles.Admin, () => _power.CpuAnswer(out _));
    }

    [Fact]
    public void ARequestAboutACpuTravelsAsBitsBesideThoseForStopping()
    {
        foreach (var request in Enum.GetValues<CpuRequest>())
        {
            for (uint cpu = 0; cpu < CpuRequestBits.MaxCpus; cpu++)
            {
                var bits = CpuRequestBits.Pack(cpu, request);
                Assert.Equal(0UL, bits & (IPower.TurnOffBit | IPower.RestartBit));
                Assert.True(CpuRequestBits.TryUnpack(bits, out var sameCpu, out var sameRequest));
                Assert.Equal((cpu, request), (sameCpu, sameRequest));
            }
        }

        Assert.False(CpuRequestBits.TryUnpack(IPower.TurnOffBit | IPower.RestartBit, out _, out _));
    }

    private static Status As(ulong badge, Func<Status> call)
    {
        IpcServer.SetCallerBadge(badge);
        try
        {
            return call();
        }
        finally
        {
            IpcServer.SetCallerBadge(0);
        }
    }

    [Fact]
    public void APressOfThePowerButtonTurnsTheMachineOff()
    {
        var button = _devices["acpi-button.1"] = new FakeDevice { Presses = 2 };
        // What was pressed before is no wish to stop now.
        _watcher.Look();
        _watcher.Look();
        Assert.Empty(_stops);
        Assert.Equal(["follows acpi-button.1"], _lines);
        Assert.Equal(1, button.Watches);
        button.Presses = 3;
        _watcher.Look();
        Assert.Equal([PowerRequest.TurnOff], _stops);
    }

    [Theory]
    [InlineData(ButtonKind.Sleep)]
    [InlineData(ButtonKind.Lid)]
    public void OtherButtonsAndLidsDoNot(ButtonKind kind)
    {
        var button = _devices["acpi-button.0"] = new FakeDevice { Kind = kind };
        _watcher.Look();
        button.Presses++;
        _watcher.Look();
        Assert.Empty(_stops);
    }

    [Fact]
    public void AButtonIsFollowedAgainAfterItsDriverWasRestarted()
    {
        var button = _devices["acpi-button.0"] = new FakeDevice { Presses = 5 };
        _watcher.Look();
        button.Answer = Status.PeerDied;
        _watcher.Look();
        Assert.False(button.IsOpen);
        // It comes back with a count of its own.
        button = _devices["acpi-button.0"] = new FakeDevice();
        _watcher.Look();
        Assert.Empty(_stops);
        button.Presses = 1;
        _watcher.Look();
        Assert.Equal([PowerRequest.TurnOff], _stops);
    }

    [Theory]
    [InlineData(ThermalState.Normal, false)]
    [InlineData(ThermalState.Passive, false)]
    [InlineData(ThermalState.Hot, false)]
    [InlineData(ThermalState.Unknown, false)]
    [InlineData(ThermalState.Critical, true)]
    public void OnlyACriticalTemperatureTurnsTheMachineOff(ThermalState state, bool isOff)
    {
        var zone = _devices["acpi-thermal.0"] = new FakeDevice { Answer = Status.WouldBlock, State = ThermalState.Critical };
        _watcher.Look();                                    // not read yet
        Assert.Empty(_stops);
        Assert.True(zone.IsOpen);
        (zone.Answer, zone.State) = (Status.Ok, state);
        _watcher.Look();
        Assert.Equal(isOff ? [PowerRequest.TurnOff] : [], _stops);
    }

    private Status Ask(ulong badge, PowerRequest request)
    {
        IpcServer.SetCallerBadge(badge);
        try
        {
            return _power.Request(request);
        }
        finally
        {
            IpcServer.SetCallerBadge(0);
        }
    }

    // A session's handle is the place of the name in the order of all names, from 1.
    private Endpoint Open(string name)
    {
        if (!_devices.TryGetValue(name, out var device))
            return default;
        device.IsOpen = true;
        return new Endpoint(Handle(name));
    }

    private FakeDevice Device(Endpoint session) => _devices.First(each => Handle(each.Key) == session.Handle).Value;

    private static ulong Handle(string name) => (ulong)(name[^1] - '0') * 2 + (name.StartsWith("acpi-button.", StringComparison.Ordinal) ? 1ul : 2);

    private sealed class FakeDevice : IButton, IThermalZone
    {
        public Status Answer { get; set; }

        public ButtonKind Kind { get; set; } = ButtonKind.Power;

        public uint Presses { get; set; }

        public ThermalState State { get; set; }

        public bool IsOpen { get; set; }

        public int Watches { get; private set; }

        public Status Read(out ButtonKind kind, out uint presses, out bool isClosed)
        {
            (kind, presses, isClosed) = (Kind, Presses, false);
            return Answer;
        }

        public Status Read(out ThermalState state, out uint temperature, out uint passive, out uint hot, out uint critical, out byte fanLevels)
        {
            state = State;
            temperature = passive = hot = critical = fanLevels = 0;
            return Answer;
        }

        public Status Watch(Notification changed)
        {
            Watches++;
            return Status.Ok;
        }
    }
}
