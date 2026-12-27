using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.PowerSubsystem;
using Xunit;

namespace DotKernel.Tests.Analyzers;

/// <summary>When the Power subsystem (#79) has the machine stopped: by whom, by which button and temperature, and only once.</summary>
public sealed class PowerTests
{
    private readonly List<PowerRequest> _stops = [];
    private readonly Dictionary<string, FakeDevice> _devices = [];
    private readonly List<string> _lines = [];
    private readonly PowerService _power;
    private readonly FirmwareWatcher _watcher;

    public PowerTests()
    {
        _power = new PowerService(_stops.Add);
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
