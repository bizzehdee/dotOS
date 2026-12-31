using DotOS.Abi;
using DotOS.Drivers.Usb;
using DotOS.Drivers.Usb.Hub;
using DotOS.Interfaces;
using DotOS.Sdk.Testing;
using DotOS.Tests.Analyzers.Block;
using Xunit;
using static DotOS.Tests.Analyzers.Usb.UsbSamples;

namespace DotOS.Tests.Analyzers.Usb;

/// <summary>The <c>usb-hub</c> driver (#82) with a simulated hub, on the real <c>xhci</c> driver and a simulated controller.</summary>
[Collection(BlockCollection.Name)]
public sealed class HubDriverTests
{
    private const string HubKey = "usb-class:09:00:00";

    [Theory]
    [InlineData(SimulatedUsbDevice.Full)]
    [InlineData(SimulatedUsbDevice.High)]
    [InlineData(SimulatedUsbDevice.Super)]
    public void WhatComesAndGoesOnAPortIsFound(uint speed)
    {
        using var bus = new Bus();
        var (port, hub) = (speed == SimulatedUsbDevice.Super ? 6 : 2, new SimulatedHub(bus.Controller, speed));
        SimulatedUsbDevice Next() => speed == SimulatedUsbDevice.Super ? Stick() : Keyboard();
        hub.PlugIn(1, Next());
        bus.Controller.PlugIn(port, hub.Device);
        using var driver = bus.Drive(hub);
        bus.Xhci.See($"port {port}.1: .* speed");
        for (var i = 1; i <= 4; i++)
        {
            hub.PlugIn(4, Next());
            bus.Xhci.See($"port {port}.4: .* speed", i);
            hub.PullOut(4);
            bus.Xhci.See($"port {port}.4: the device is gone", i);
        }

        Assert.Equal(2, bus.Controller.EnabledSlots);
        Assert.Equal((true, 4u, speed == SimulatedUsbDevice.High ? 1u : 0), bus.Controller.HubOf(hub.Device));
        Assert.Equal(speed == SimulatedUsbDevice.Super ? 0 : null, hub.Depth);
        // A USB 3 port needs none.
        Assert.Equal(speed == SimulatedUsbDevice.Super ? 0 : 5, hub.Resets);
        Assert.Equal(["4 ports"], driver.Lines);
    }

    /// <summary>Each hub's driver finds the next one.</summary>
    [Theory]
    [InlineData(SimulatedUsbDevice.High)]
    [InlineData(SimulatedUsbDevice.Super)]
    public void AHubBehindAHubWorks(uint speed)
    {
        using var bus = new Bus();
        var port = speed == SimulatedUsbDevice.Super ? 6 : 2;
        var (outer, inner) = (new SimulatedHub(bus.Controller, speed), new SimulatedHub(bus.Controller, speed, 10));
        bus.Controller.PlugIn(port, outer.Device);
        using var first = bus.Drive(outer);
        outer.PlugIn(3, inner.Device);
        using var second = bus.Drive(inner, 2);
        inner.PlugIn(9, Stick(speed));
        bus.Xhci.See($"port {port}.3.9: 46f4:0001, .* speed");
        Assert.Equal(speed == SimulatedUsbDevice.Super ? 1 : null, inner.Depth);
        outer.PullOut(3);
        bus.Xhci.Until(() => second.HasEnded && bus.Controller.EnabledSlots == 1);
        Assert.False(first.HasEnded);
    }

    [Fact]
    public void AQuickSwapIsNoticed()
    {
        using var bus = new Bus();
        var hub = new SimulatedHub(bus.Controller, SimulatedUsbDevice.High);
        hub.PlugIn(2, Keyboard());
        bus.Controller.PlugIn(2, hub.Device);
        using var driver = bus.Drive(hub);
        bus.Xhci.See("port 2.2: 0627:0001, full speed");
        hub.Swap(2, Stick(SimulatedUsbDevice.High));
        bus.Xhci.See("port 2.2: the device is gone");
        bus.Xhci.See("port 2.2: 46f4:0001, high speed");
        hub.TurnOff(2);
        bus.Xhci.See("port 2.2: 46f4:0001, high speed", 2);
        hub.Overload(2);
        bus.Xhci.See("port 2.2: the device is gone", 3);
        driver.See("port 2: has power again");
        hub.ChangePower();
        hub.PlugIn(2, Keyboard());
        bus.Xhci.See("port 2.2: 0627:0001, full speed", 2);
    }

    /// <summary>The change of the one that went and of the one that came are acknowledged as one.</summary>
    [Theory]
    [InlineData(SimulatedUsbDevice.High)]
    [InlineData(SimulatedUsbDevice.Super)]
    public void ADeviceThatComesWhileTheLastIsAcknowledgedIsFound(uint speed)
    {
        using var bus = new Bus();
        var (port, hub) = (speed == SimulatedUsbDevice.Super ? 6 : 2, new SimulatedHub(bus.Controller, speed));
        hub.PlugIn(1, Stick(speed));
        bus.Controller.PlugIn(port, hub.Device);
        using var driver = bus.Drive(hub);
        bus.Xhci.See($"port {port}.1: .* speed");
        hub.PlugInBeforeAcknowledged = (1, Stick(speed));
        hub.PullOut(1);
        bus.Xhci.See($"port {port}.1: the device is gone");
        bus.Xhci.See($"port {port}.1: .* speed", 2);
    }

    /// <summary>It is tried three times and turned off; the rest works, and so does what is plugged in after it.</summary>
    [Theory]
    [InlineData(SimulatedUsbDevice.High, "reset")]
    [InlineData(SimulatedUsbDevice.Super, "reset")]
    [InlineData(SimulatedUsbDevice.High, "address")]
    [InlineData(SimulatedUsbDevice.Super, "address")]
    [InlineData(SimulatedUsbDevice.High, "stalls")]
    public void ADeviceThatDoesNotWorkIsLeftAlone(uint speed, string defect)
    {
        using var bus = new Bus();
        var (port, hub, bad) = (speed == SimulatedUsbDevice.Super ? 6 : 2, new SimulatedHub(bus.Controller, speed), Stick(speed));
        (bad.FailsReset, bad.FailsAddress, bad.Stalls) = (defect == "reset", defect == "address", defect == "stalls");
        hub.PlugIn(1, bad);
        hub.PlugIn(2, Stick(speed));
        bus.Controller.PlugIn(port, hub.Device);
        using var driver = bus.Drive(hub);
        driver.See("port 1: the device does not work: .*; trying again", 2);
        driver.See("port 1: the device does not work: .*; leaving it alone");
        bus.Xhci.See($"port {port}.2: 46f4:0001, .* speed");
        if (speed == SimulatedUsbDevice.High)
            Assert.False(hub.IsOn(1));
        // Another on the controller's own port gets the address too.
        bus.Controller.PlugIn(3, Keyboard());
        bus.Xhci.See("port 3: 0627:0001, full speed");
        hub.Swap(1, Stick(speed));
        bus.Xhci.See($"port {port}.1: 46f4:0001, .* speed");
        Assert.Equal(1, bus.Controller.Starts);
    }

    public static TheoryData<string> Defects => ["descriptor", "short", "ports", "endpoint", "status"];

    /// <summary>What a hub says of itself is not to be trusted. Its driver ends, or does nothing, and the bus goes on.</summary>
    [Theory]
    [MemberData(nameof(Defects))]
    public void AHubThatIsNoneDoesNoHarm(string defect)
    {
        using var bus = new Bus();
        var hub = new SimulatedHub(bus.Controller, SimulatedUsbDevice.High);
        var answer = hub.Device.OnRequest!;
        switch (defect)
        {
            case "endpoint":
                hub.Device.Configuration[18 + 3] = 2;
                hub.Device.Configuration[18 + 5] = 2;
                break;
            case "status":
                hub.RefusesStatus = true;
                break;
            default:
                hub.Device.OnRequest = (setup, data) => (setup & 0xFFFF) != 0x06A0 ? answer(setup, data) : defect switch
                {
                    "descriptor" => null,
                    "short" => [9, 0x29, 4],
                    _ => [9, 0x29, 0, 0, 0, 0, 0],
                };
                break;
        }

        hub.PlugIn(1, Keyboard());
        bus.Controller.PlugIn(2, hub.Device);
        using var driver = bus.Drive(hub, isRight: defect == "status");
        if (defect != "status")
            driver.See("the hub does not work: .*");
        bus.Controller.PlugIn(1, Keyboard());
        bus.Xhci.See("port 1: 0627:0001, full speed");
        Assert.Equal(2, bus.Controller.EnabledSlots);
    }

    /// <summary>It ends in the middle of anything, and the next one starts anew.</summary>
    [Fact]
    public void ADriverCanBeStoppedAtAnyTime()
    {
        using var bus = new Bus();
        var hub = new SimulatedHub(bus.Controller, SimulatedUsbDevice.High);
        hub.PlugIn(1, Keyboard());
        hub.PlugIn(3, Stick(SimulatedUsbDevice.High));
        bus.Controller.PlugIn(2, hub.Device);
        for (var i = 0; i < 12; i++)
        {
            using var driver = bus.Drive(hub);
            Thread.Sleep(i * 37);
        }

        using var last = bus.Drive(hub);
        bus.Xhci.Until(() => bus.Xhci.Reported.Count(each => !each.IsRemoved) == 3);
        Assert.Equal(3, bus.Controller.EnabledSlots);
    }

    /// <summary>Many things at once, in every order: at the end everything that is there works, and nothing else is known.</summary>
    [Fact]
    public void WhateverHappensTheEndIsRight()
    {
        using var bus = new Bus();
        var random = new Random(82);
        var hubs = new[] { new SimulatedHub(bus.Controller, SimulatedUsbDevice.High), new SimulatedHub(bus.Controller, SimulatedUsbDevice.High) };
        bus.Controller.PlugIn(1, hubs[0].Device);
        using var first = bus.Drive(hubs[0]);
        bus.Controller.PlugIn(2, hubs[1].Device);
        using var second = bus.Drive(hubs[1], 2);
        var isThere = new bool[2, 5];
        for (var i = 0; i < 60; i++)
        {
            var (hub, port) = (random.Next(2), random.Next(1, 5));
            if (isThere[hub, port])
                hubs[hub].PullOut(port);
            else
                hubs[hub].PlugIn(port, random.Next(2) == 0 ? Keyboard() : Stick(SimulatedUsbDevice.High));
            isThere[hub, port] = !isThere[hub, port];
            Thread.Sleep(random.Next(60));
        }

        var expected = 2 + isThere.Cast<bool>().Count(each => each);
        bus.Xhci.Until(() => bus.Controller.EnabledSlots == expected && bus.Xhci.Reported.Count(each => !each.IsRemoved) == expected, $"{expected} devices");
        Assert.Equal(1, bus.Controller.Starts);
    }

    [Theory]
    [InlineData(SimulatedUsbDevice.High)]
    [InlineData(SimulatedUsbDevice.Super)]
    public void WhatIsOnItGoesOnAfterTheMachineSlept(uint speed)
    {
        using var bus = new Bus();
        var (port, hub) = (speed == SimulatedUsbDevice.Super ? 6 : 2, new SimulatedHub(bus.Controller, speed));
        var stick = Stick(speed);
        hub.PlugIn(1, stick);
        hub.PlugIn(3, Stick(speed));
        hub.PlugIn(4, Stick(speed));
        bus.Controller.PlugIn(port, hub.Device);
        using var driver = bus.Drive(hub);
        bus.Xhci.See($"port {port}\\.[134]: 46f4.*", 3);
        var client = bus.Xhci.Client("usb-class:08:06:50", Array.FindIndex([.. bus.Xhci.Lines.Where(line => line.Contains("46f4"))], line => line.StartsWith($"port {port}.1")) + 1);
        var asked = client.Receive(StickIn, 512);
        for (var i = 1; i <= 3; i++)
        {
            driver.Sleep(() =>
            {
                if (i != 1)
                    return;
                hub.PullOut(3);
                hub.Swap(4, new SimulatedUsbDevice(0x1234, 0x5678, speed, speed == SimulatedUsbDevice.Super ? 512 : 64));
            });
            bus.Xhci.See($"port {port}.1: the device is back", i);
            bus.Controller.Act(() => stick.Endpoints[StickIn].ToSend.Enqueue([(byte)i]));
            bus.Controller.Stir();
            var (transfer, result, data) = client.Next();
            Assert.Equal((asked, Status.Ok), (transfer, result));
            Assert.Equal([(byte)i], data);
            asked = client.Receive(StickIn, 512);
        }

        bus.Xhci.See($"port {port}.3: the device is gone");
        bus.Xhci.See($"port {port}.4: the device is gone");
        bus.Xhci.See($"port {port}.4: 1234:5678, .*");
        Assert.Equal(2, bus.Xhci.Removed.Count);
        Assert.Equal((true, 4u, speed == SimulatedUsbDevice.High ? 1u : 0), bus.Controller.HubOf(hub.Device));
        Assert.Equal(["4 ports"], driver.Lines);
    }

    /// <summary>A controller and its driver.</summary>
    private sealed class Bus : IDisposable
    {
        public Bus()
        {
            var memory = new HostMemory();
            Controller = new SimulatedXhci(memory);
            Xhci = new RunningXhci(Controller, memory);
        }

        public SimulatedXhci Controller { get; }

        public RunningXhci Xhci { get; }

        public RunningHub Drive(SimulatedHub hub, int which = 1, bool isRight = true) => new(Xhci, hub, which, isRight);

        public void Dispose() => Xhci.Dispose();
    }

    /// <summary>The hub's driver at work, on a thread of its own.</summary>
    private sealed class RunningHub : IDisposable
    {
        private readonly RunningXhci _bus;
        private readonly SimulatedHub _hub;
        private readonly bool _isRight;
        private readonly UsbLink _link;
        private readonly Thread _worker;
        private readonly List<string> _lines = [];
        private Exception? _failure;

        public RunningHub(RunningXhci bus, SimulatedHub hub, int which, bool isRight)
        {
            (_bus, _hub, _isRight) = (bus, hub, isRight);
            var usb = new UsbInterfaceProxy(bus.Find(HubKey, which).Endpoint);
            Assert.Equal(Status.Ok, UsbLink.Open(new CopyingBus(usb), () => (ulong)Environment.TickCount64, out var link));
            _link = link!;
            var driver = new UsbHub(_link, line =>
            {
                lock (_lines)
                    _lines.Add(line);
            });
            _worker = new Thread(() =>
            {
                try
                {
                    driver.Run();
                }
                catch (Exception e)
                {
                    _failure = e;
                }
            });
            _worker.Start();
        }

        /// <summary>The machine sleeps, as Device has it done.</summary>
        public void Sleep(Action? meanwhile = null)
        {
            _link.Suspend();
            _bus.Until(() => _link.IsResting, "rest");
            _bus.Sleep(meanwhile);
            _link.Resume();
        }

        public bool HasEnded => !_worker.IsAlive;

        public string[] Lines
        {
            get
            {
                lock (_lines)
                    return [.. _lines];
            }
        }

        public void See(string pattern, int count = 1) =>
            _bus.Until(() => Lines.Count(line => System.Text.RegularExpressions.Regex.IsMatch(line, $"^{pattern}$")) >= count, $"{pattern} among [{string.Join("; ", Lines)}]");

        public void Dispose()
        {
            _link.Cancel();
            _worker.Join();
            _link.Close();
            Assert.Null(_failure);
            if (_isRight)
                Assert.Empty(_hub.Mistakes);
        }
    }
}
