using DotOS.Abi;
using DotOS.Drivers.Acpi;
using DotOS.Interfaces;
using DotOS.Subsystems;
using DotOS.Ipc;
using DotOS.Sdk.Testing;
using DotOS.ShellSubsystem;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>The shell's commands (#149) against a fake Device and Time: what each asks for and what it prints.</summary>
public sealed class ShellTests
{
    private const ulong December22 = 1_797_937_948_000_000_000;

    private readonly FakeDevice _device = new();
    private readonly FakeTime _time = new();
    private readonly List<string> _lines = [];
    private readonly List<Endpoint> _closed = [];
    private readonly List<string> _ejected = [];
    private Status _ejection;

    private PackageCommands Packages => new(null!, (string _, out Endpoint file) => { file = default; return Status.NotFound; }, _ => { }, (name, arguments) => { _started.Add(name + "(" + arguments + ")"); return _startStatus; }, null!, _lines.Add);

    private readonly List<string> _started = [];
    private Status _startStatus = Status.NotFound;

    // FileCommandTests has these.
    private FileCommands Files => new(null!, (_, _) => false, (_, _, _) => { }, _lines.Add);

    // TrustCommandsTests has these.
    private TrustCommands Trust => new(null!, null!, _ => { }, _lines.Add);

    private readonly FakePower _power = new();

    private IPower? Power { get; set; }

    private PermissionCommands NoPermissions => new(new AppRights(null, null, _ => null), _lines.Add);

    [Fact]
    public void ShutdownAndRestartAskPower()
    {
        Assert.Equal(["this system has no Power subsystem"], Run("shutdown"));
        Power = _power;
        Assert.Equal(["shutting down; everything is ended in order first"], Run("shutdown"));
        Assert.Equal(["restarting; everything is ended in order first"], Run("restart"));
        Assert.Equal([PowerRequest.TurnOff, PowerRequest.Restart], _power.Requests);
        _power.Answer = Status.AlreadyExists;
        Assert.Equal(["the machine is stopping already"], Run("restart"));
        _power.Answer = Status.MissingRights;
        Assert.Equal(["failed: status 7"], Run("shutdown"));
    }

    /// <summary>#109.</summary>
    [Fact]
    public void SuspendSaysHowItWent()
    {
        Assert.Equal(["this system has no Power subsystem"], Run("power suspend"));
        Power = _power;
        Assert.Equal(["suspending", "the machine is awake again"], Run("power suspend"));
        _power.Sleep = (Status.NotImplemented, "");
        Assert.Equal(["suspending", "this machine cannot be suspended"], Run("power suspend"));
        _power.Sleep = (Status.DeviceError, "the driver ahci");
        Assert.Equal(["suspending", "the machine was not suspended: the driver ahci (status 15)"], Run("power suspend"));
        _power.Answer = Status.WouldBlock;
        Assert.Equal(["the machine is being suspended already"], Run("power suspend"));
        _power.Answer = Status.AlreadyExists;
        Assert.Equal(["the machine is stopping already"], Run("power suspend"));
        Assert.Equal(["power, or power profile [name], or power suspend"], Run("power suspend now"));
    }

    private sealed class FakePower : IPower
    {
        public Status Answer { get; set; }

        public List<PowerRequest> Requests { get; } = [];

        public Status Request(PowerRequest request)
        {
            Requests.Add(request);
            return Answer;
        }

        // CPU 0 booted; the answer comes at the second look.
        public bool[] IsOn { get; } = [true, true, false];

        private (Status Result, bool IsOnline) _cpu;
        private int _looks;

        public Status AskCpu(uint cpu, CpuRequest request)
        {
            if (Answer != Status.Ok)
                return Answer;
            _looks = 0;
            _cpu = cpu >= IsOn.Length ? (Status.NotFound, false)
                : request == CpuRequest.Look ? (Status.Ok, IsOn[cpu])
                : IsOn[cpu] == (request == CpuRequest.BringBack) ? (Status.AlreadyExists, IsOn[cpu])
                : cpu == 0 ? (Status.NotImplemented, true)
                : (Status.Ok, IsOn[cpu] = !IsOn[cpu]);
            return Status.Ok;
        }

        public Status CpuAnswer(out bool isOnline)
        {
            isOnline = _cpu.IsOnline;
            return _looks++ == 0 ? Status.WouldBlock : _cpu.Result;
        }

        public Status CpuDone(Status result, bool isOnline) => throw new NotSupportedException();

        /// <summary>What comes of a suspension, at the third look.</summary>
        public (Status Result, string RefusedBy) Sleep { get; set; } = (Status.Ok, "");

        public Status Suspend()
        {
            _looks = 0;
            return Answer;
        }

        public Status SuspendAnswer(out string refusedBy)
        {
            refusedBy = _looks < 2 ? string.Empty : Sleep.RefusedBy;
            return _looks++ < 2 ? Status.WouldBlock : Sleep.Result;
        }

        public Status SuspendDone(Status result, string refusedBy) => throw new NotSupportedException();

        private PowerProfile _profile;

        public Status SetProfile(PowerProfile profile)
        {
            _profile = profile;
            return Answer;
        }

        public Status GetProfile(out PowerProfile profile)
        {
            profile = _profile;
            return Answer;
        }
    }

    private int _pauses;

    [Fact]
    public void ThePowerProfileIsShownAndChanged()
    {
        Assert.Equal(["this system has no Power subsystem"], Run("power profile"));
        Power = _power;
        Assert.Equal(["power profile: balanced"], Run("power profile"));
        Assert.Equal(["power profile: saver"], Run("power profile saver"));
        Assert.Equal(["power profile: saver"], Run("power profile"));
        Assert.Equal(["the power profiles are balanced, performance and saver"], Run("power profile fast"));
        Assert.Equal(["power, or power profile [name], or power suspend"], Run("power off"));
        _power.Answer = Status.NoSpace;
        Assert.Equal(["failed: status 16"], Run("power profile performance"));
    }

    [Fact]
    public void CpusAreListedStoppedAndStarted()
    {
        Assert.Equal(["this system has no Power subsystem"], Run("cpu"));
        Power = _power;
        Assert.Equal(["cpu 0  on", "cpu 1  on", "cpu 2  off"], Run("cpu"));
        Assert.Equal(4, _pauses);
        Assert.Equal(["cpu 1 is off"], Run("cpu off 1"));
        Assert.Equal(["cpu 1 is off already"], Run("cpu off 1"));
        Assert.Equal(["cpu 1 is on"], Run("cpu on 1"));
        Assert.Equal(["cpu 0 is on already"], Run("cpu on 0"));
        Assert.StartsWith("cpu 0 has to stay on: ", Assert.Single(Run("cpu off 0")));
        Assert.Equal(["there is no cpu 3"], Run("cpu off 3"));
        foreach (var wrong in new[] { "cpu off", "cpu 1", "cpu of 1", "cpu on x", "cpu on -1", "cpu on 1 2" })
            Assert.StartsWith("cpu, or ", Assert.Single(Run(wrong)));
        _power.Answer = Status.WouldBlock;
        Assert.Equal(["another cpu is changing; try again"], Run("cpu off 1"));
    }

    private Status Eject(string device)
    {
        _ejected.Add(device);
        return _ejection;
    }

    [Theory]
    [InlineData(Status.Ok, "nvme.0 can be taken out now")]
    [InlineData(Status.NotFound, "no device is called nvme.0")]
    [InlineData(Status.NotImplemented, "nvme.0 cannot be taken out while the system runs")]
    [InlineData(Status.WouldBlock, "nvme.0 is still in use and stays; what was written to it may not be on it")]
    [InlineData(Status.TimedOut, "drv eject failed: status 11")]
    public void EjectSaysWhetherTheDeviceCanBeTakenOut(Status status, string line)
    {
        _ejection = status;
        Assert.Equal([line], Run("drv eject nvme.0"));
        Assert.Equal(["nvme.0"], _ejected);
        Assert.StartsWith("usage:", Assert.Single(Run("drv eject")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \t ")]
    public void ABlankLineDoesNothing(string line) => Assert.Empty(Run(line));

    [Fact]
    public void ExitEndsTheShellAndNothingElseDoes()
    {
        Assert.False(new Commands(_device, _time, _lines.Add, _closed.Add, Eject, Packages, Trust, Files, new NetworkCommands(null, NoPermissions, null, RunApp, _lines.Add), NoPermissions, new MemoryCommand(null, _lines.Add), Power, new CpuCommand(Power, _lines.Add, () => _pauses++), new SuspendCommand(Power, _lines.Add, () => _pauses++)).Run(" exit "));
        Assert.Equal(["nonsense: no such command or app; try help"], Run("nonsense"));
        Assert.Contains(Run("help"), line => line.StartsWith("drv kill <driver>", StringComparison.Ordinal));
    }

    [Fact]
    public void AWordThatIsNoCommandStartsTheAppOfThatName()
    {
        _startStatus = Status.Ok;
        Assert.Equal(["started hello-app"], Run("hello-app  b a"));
        Assert.Equal(["started time"], Run("run time now"));
        // The commands come first, so no app can be taken for one.
        _time.Status = Status.WouldBlock;
        Assert.Equal(["no clock has set the time yet"], Run("time"));
        Assert.Equal(["hello-app(b a)", "time(now)"], _started);
        _startStatus = Status.InvalidArgument;
        Assert.Equal(["network: no such command or app; try help"], Run("network"));
        _startStatus = Status.MissingRights;
        Assert.StartsWith("bad may not run", Assert.Single(Run("bad")));
        _startStatus = Status.Ok;
        Assert.Empty(Run("ping example.org"));
        Assert.Equal("ping example.org", _ran);
    }

    private string _ran = "";

    private bool RunApp(string name, string arguments)
    {
        _ran = name + " " + arguments;
        return true;
    }

    [Fact]
    public void TimeSaysTheDateAndWhereItCameFrom()
    {
        _time.Status = Status.WouldBlock;
        Assert.Equal(["no clock has set the time yet"], Run("time"));
        _time.Status = Status.Ok;
        Assert.Equal(["2026-12-22 11:12:28 UTC (from the machine's clock)"], Run("time"));
        _time.From = UtcSource.Seed;
        Assert.Equal(["2026-12-22 11:12:28 UTC (from the boot loader)"], Run("time"));
        _time.From = UtcSource.Network;
        Assert.Equal(["2026-12-22 11:12:28 UTC (from the network)"], Run("time"));
        _time.Status = Status.PeerDied;
        Assert.Equal(["time failed: status 9"], Run("time"));
    }

    [Fact]
    public void DevicesPrintsTheTree()
    {
        _device.Nodes.Add((1, 0, "bus:platform-dt", "dt-platform", ""));
        _device.Nodes.Add((3, 1, "bus:pci-host", "pci", ""));
        _device.Nodes.Add((2, 0, "bus:boot-framebuffer", "boot-framebuffer", "boot-framebuffer.0"));
        _device.Nodes.Add((4, 3, "pci:8086:29c0", "", ""));
        Assert.Equal(
        [
            "bus:platform-dt                   dt-platform",
            "  bus:pci-host                    pci",
            "    pci:8086:29c0                 -",
            "bus:boot-framebuffer              boot-framebuffer (boot-framebuffer.0)",
        ], Run("devices"));
        _device.Answer = Status.MissingRights;
        Assert.Equal(["devices failed: status 7"], Run("devices"));
    }

    /// <summary>The nodes come from separate calls, so a parent can be missing, and nothing may loop or vanish.</summary>
    [Fact]
    public void ATreeWithMissingOrCircularParentsShowsEachNodeOnce()
    {
        DeviceNode[] nodes = [new(5, 99, "orphan", "", ""), new(6, 7, "a", "", ""), new(7, 6, "b", "", ""), new(8, 8, "self", "", "")];
        var lines = DeviceTree.Lines(nodes);
        Assert.Equal(["orphan", "a", "b", "self"], lines.Select(line => line.Trim().Split(' ')[0]));
    }

    [Theory]
    [InlineData("load")]
    [InlineData("unload")]
    [InlineData("reload")]
    [InlineData("kill")]
    public void DrvAsksDevice(string verb)
    {
        Assert.Equal([$"asked Device to {verb} ps2"], Run($"drv  {verb}\tps2"));
        Assert.Equal([$"{verb} ps2"], _device.Asked);
        _device.Answer = Status.NotFound;
        Assert.Equal(["no driver is called ps3"], Run($"drv {verb} ps3"));
        _device.Answer = Status.MissingRights;
        Assert.Equal([$"drv {verb} failed: status 7"], Run($"drv {verb} ps2"));
    }

    [Fact]
    public void DrvSaysWhatIsWrong()
    {
        _device.Answer = Status.InvalidArgument;
        Assert.Equal(["ps2 is not running"], Run("drv kill ps2"));
        Assert.Equal(["drv swap: no such command; try help"], Run("drv swap ps2"));
        foreach (var line in new[] { "drv", "drv load", "drv list now please" })
            Assert.StartsWith("usage: drv list", Assert.Single(Run(line)));
    }

    [Fact]
    public void DrvInstallTakesAPathWithSpaces()
    {
        Assert.Equal(["there is no /Volumes/my disk/pci.dkpkg"], Run("drv install /Volumes/my disk/pci.dkpkg"));
        Assert.StartsWith("usage: drv list", Assert.Single(Run("drv install")));
    }

    [Fact]
    public void DrvListSaysWhichRun()
    {
        _device.Drivers.Add(("pci", "0.1.0", true, 1));
        _device.Drivers.Add(("pl011", "0.1.0", false, 0));
        Assert.Equal(["pci 0.1.0 running, devices: 1", "pl011 0.1.0 stopped"], Run("drv list"));
    }

    /// <summary>Through the real drivers' readings and the generated proxies, each session closed again.</summary>
    [Fact]
    public void PowerShowsWhatTheDriversPublish()
    {
        Assert.Equal(["the firmware describes no battery, adapter, button, lid or thermal zone"], Run("power"));
        var firmware = new FakeFirmware
        {
            [AcpiValue.AcOnline] = 1,
            [AcpiValue.LidOpen] = 0,
            [AcpiValue.Temperature] = 3182,
            [AcpiValue.CriticalLimit] = 3732,
            Battery = (1, 12_000, 40_050, 11_400),
        };
        var unread = new AcAdapter(9, firmware);
        WatchedDevice[] devices = [new Battery(1, firmware), new AcAdapter(2, firmware), new Button(3, ButtonKind.Lid, firmware), new Button(4, ButtonKind.Power, null),
            new ThermalZone(5, firmware)];
        foreach (var device in devices)
            device.Refresh();
        devices[3].Notified(0x80);
        string[] drivers = ["acpi-battery", "acpi-ac", "acpi-button", "acpi-button", "acpi-thermal", "acpi-ac"];
        foreach (var (device, driver) in devices.Append(unread).Zip(drivers))
        {
            var name = $"{driver}.{device.Id}";
            _device.Nodes.Add((device.Id, 0, "acpi:X", driver, name));
            _device.Sessions[name] = HostIpc.Serve(device.Dispatcher);
        }

        _device.Nodes.Add((10, 0, "pci:8086:29c0", "", ""));
        _device.Nodes.Add((11, 0, "bus:boot-clock", "boot-clock", "boot-clock.0"));
        _device.Nodes.Add((12, 0, "acpi:GONE", "acpi-ac", "acpi-ac.12"));
        Assert.Equal(
        [
            "acpi-battery.1: 80%, 40.0 of 50.0 Wh, discharging at 12.0 W, 11.4 V, 37 cycles, Maker Model",
            "acpi-ac.2: plugged in",
            "acpi-button.3: lid closed",
            "acpi-button.4: power button, pressed 1 time",
            "acpi-thermal.5: 45.0 C, fan levels on: 0, limits: critical 100.0 C",
            "acpi-ac.9: not read yet",
        ], Run("power"));
        Assert.Equal(6, _closed.Count);
        firmware.Battery = (6, uint.MaxValue, uint.MaxValue, uint.MaxValue);
        devices[0].Refresh();
        Assert.Contains("acpi-battery.1: charge unknown, charging, almost empty, 37 cycles, Maker Model", Run("power"));
        firmware[AcpiValue.Status] = 0x0F;
        devices[0].Refresh();
        Assert.Contains("acpi-battery.1: no battery", Run("power"));
    }

    /// <summary>The calendar against .NET's own, over leap years, century years and the ends of months.</summary>
    [Fact]
    public void DatesMatchTheCalendar()
    {
        var random = new Random(149);
        var days = Enumerable.Range(0, 3000).Select(_ => (long)random.Next(0, 180_000))
            .Concat([0, 58, 59, 60, 11_015, 11_016, 11_017, 47_540, 47_541]);
        foreach (var day in days)
        {
            var time = DateTime.UnixEpoch.AddDays(day).AddSeconds(random.Next(0, 86400));
            var nanoseconds = (ulong)(time - DateTime.UnixEpoch).TotalSeconds * 1_000_000_000 + 999_999_999;
            Assert.Equal(time.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", System.Globalization.CultureInfo.InvariantCulture), UtcText.Format(nanoseconds));
        }
    }

    private List<string> Run(string line)
    {
        _lines.Clear();
        Assert.True(new Commands(_device, _time, _lines.Add, _closed.Add, Eject, Packages, Trust, Files, new NetworkCommands(null, NoPermissions, null, RunApp, _lines.Add), NoPermissions, new MemoryCommand(null, _lines.Add), Power, new CpuCommand(Power, _lines.Add, () => _pauses++), new SuspendCommand(Power, _lines.Add, () => _pauses++)).Run(line));
        return [.. _lines];
    }

    private sealed class FakeTime : ITime
    {
        public Status Status { get; set; }

        public UtcSource From { get; set; } = UtcSource.Clock;

        public Status UtcNow(out ulong unixNanoseconds)
        {
            unixNanoseconds = December22;
            return Status;
        }

        public Status Source(out UtcSource source)
        {
            source = From;
            return Status.Ok;
        }

        public Status Monotonic(out ulong nanoseconds) => throw new NotSupportedException();

        public Status SetUtc(ulong unixNanoseconds) => throw new NotSupportedException();

        public Status SeedUtc(ulong unixNanoseconds) => throw new NotSupportedException();
    }

    private sealed class FakeDevice : IDeviceManager
    {
        public Status InstalledDriver(string name, out string version, out bool isPartOfSystem) => throw new NotSupportedException();

        public List<(ulong Id, ulong Parent, string Key, string Driver, string Name)> Nodes { get; } = [];

        public List<(string Name, string Version, bool Running, uint Devices)> Drivers { get; } = [];

        public List<string> Asked { get; } = [];

        public Status Answer { get; set; }

        public Status NodeAt(uint index, out ulong node, out ulong parent, out string matchKey, out string driver, out string name)
        {
            var found = index < Nodes.Count;
            (node, parent, matchKey, driver, name) = found ? Nodes[(int)index] : (0, 0, "", "", "");
            return Answer != Status.Ok ? Answer : found ? Status.Ok : Status.NotFound;
        }

        public Status List(uint index, out string driver, out string version, out bool running, out uint devices)
        {
            var found = index < Drivers.Count;
            (driver, version, running, devices) = found ? Drivers[(int)index] : ("", "", false, 0);
            return found ? Status.Ok : Status.NotFound;
        }

        public Status Load(string driver) => Ask("load", driver);

        public Status Unload(string driver) => Ask("unload", driver);

        public Status Reload(string driver) => Ask("reload", driver);

        public Status Kill(string driver) => Ask("kill", driver);

        public Status BeginNode(string matchKeys, ulong parent, out ulong node) => throw new NotSupportedException();

        public Status RouteInterrupt(ulong node, uint source, uint line, bool level, bool activeLow) => throw new NotSupportedException();

        public Status AddResource(ulong node, Capability resource, ResourceKind kind, byte index) => throw new NotSupportedException();

        public Status CommitNode(ulong node) => throw new NotSupportedException();

        public Status HasNode(ulong node) => Status.NotImplemented;

        public Status CheckDriver(string name, MemoryObject archive, bool anyVersion, out string problem)
        {
            problem = "";
            return Status.NotImplemented;
        }

        public Status UseDriver(string name, MemoryObject archive, bool reload, out string problem)
        {
            problem = "";
            return Status.NotImplemented;
        }

        public Status RemoveNode(ulong node, bool surprise) => throw new NotSupportedException();

        public Status Publish(ulong device, Endpoint endpoint) => throw new NotSupportedException();

        public Dictionary<string, Endpoint> Sessions { get; } = [];

        public Status OpenSession(string name, out Endpoint session) => Sessions.TryGetValue(name, out session) ? Status.Ok : Status.NotFound;

        public Status UsePackages(MemoryObject packages) => throw new NotSupportedException();

        public Status StartPlatform() => throw new NotSupportedException();

        public Status ReportChild(ulong parent, string matchKeys, out ulong child) => throw new NotSupportedException();

        public Status DescribeResource(ulong child, ResourceKind kind, ulong a, ulong b, ulong c, byte index) => throw new NotSupportedException();

        public Status CommitChild(ulong child) => throw new NotSupportedException();

        public Status ReleaseResource(ulong device, ResourceKind kind, byte index) => throw new NotSupportedException();

        public Status UseServices(Endpoint input, Endpoint time, Endpoint console) => throw new NotSupportedException();

        public Status Refeed(uint feeds) => throw new NotSupportedException();

        public Status NotifyDevice(string name, uint value) => throw new NotSupportedException();

        public Status CheckSlot(string bridge, uint bus, uint slot) => throw new NotSupportedException();

        public Status EjectSlot(string bridge, uint bus, uint slot, Notification done) => throw new NotSupportedException();

        public Status EjectDevice(string name, bool surprise, Notification done) => throw new NotSupportedException();

        public Status OpenConfiguration(ulong device, uint requesterId, out Capability page) => throw new NotSupportedException();

        public Status NextPublished(ulong after, out string name, out ulong publication, out ulong node, out bool isLeaving) => throw new NotSupportedException();

        public Status ReleaseBlockDevice(ulong publication, Status status) => throw new NotSupportedException();

        public Status Eject(string name, Notification done) => throw new NotSupportedException();

        public Status SlotEvent(ulong device, uint bus, uint slot, bool eject) => throw new NotSupportedException();

        public Status RemoveAll(Notification done) => throw new NotSupportedException();

        public Status SuspendDrivers(Notification done) => throw new NotSupportedException();

        public Status SuspendAnswer(out string refusedBy) => throw new NotSupportedException();

        public Status ResumeDrivers(Notification done) => throw new NotSupportedException();

        public Status WatchPublished(Notification changed) => throw new NotSupportedException();

        private Status Ask(string verb, string driver)
        {
            if (Answer == Status.Ok)
                Asked.Add(verb + " " + driver);
            return Answer;
        }
    }
}
