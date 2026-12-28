using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Sdk.Testing;
using DotKernel.Tests.Analyzers.Block;
using Xunit;
using static DotKernel.Tests.Analyzers.Usb.UsbSamples;

namespace DotKernel.Tests.Analyzers.Usb;

/// <summary>Devices behind hubs (#82), as the <c>xhci</c> driver sees them: the test is the hubs' driver, honest or not.</summary>
[Collection(BlockCollection.Name)]
public sealed class UsbHubTests
{
    private const string HubKey = "usb-class:09:00:00";
    private const string StickKey = "usb-class:08:06:50";
    private const string KeyboardKey = "usb-class:03:01:01";

    /// <summary>A slow keyboard behind a fast hub needs its translator, and one behind another hub of the same kind the nearest.</summary>
    [Fact]
    public void AKeyboardWorksBehindTwoHubs()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        var (outer, inner, keyboard) = (Hub(SimulatedUsbDevice.High), Hub(SimulatedUsbDevice.High), Keyboard());
        device.PlugIn(2, outer);
        using var driver = new RunningXhci(device, memory);
        var first = driver.Client(HubKey);
        Assert.Equal(Status.Ok, SetHub(first, 7, 2));
        Assert.Equal((true, 7u, 2u), device.HubOf(outer));
        Assert.Equal(Status.Ok, Attach(device, first, outer, 7, inner));
        var second = driver.Client(HubKey, 2);
        Assert.Equal(1u, second.Depth);
        Assert.Equal(Status.Ok, SetHub(second, 4));
        Assert.Equal(Status.Ok, Attach(device, second, inner, 3, keyboard));
        driver.See("port 2.7.3: 0627:0001, full speed");

        var client = driver.Client(KeyboardKey);
        Assert.Equal(2u, client.Depth);
        client.Receive(KeyboardIn, 8);
        device.Act(() => keyboard.Endpoints[KeyboardIn].ToSend.Enqueue([1]));
        device.Stir();
        Assert.Equal([1], client.Next().Data);
        // What the translator still holds for a request that was given up is cleared, at the hub that has it.
        device.Act(() => keyboard.IsSilent = true);
        client.Ask(0x80 | 2UL << 48, [], out _);
        Thread.Sleep(20);
        client.Usb.GiveUp(0);
        Assert.Equal(Status.TimedOut, client.Next().Result);
        driver.Until(() => inner.Requests.Any(setup => (setup & 0xFFFF) == 0x0823 && setup >> 32 == 1), "the request to the translator");
        Assert.DoesNotContain(outer.Requests, setup => (setup & 0xFFFF) == 0x0823);
    }

    [Theory]
    [InlineData(SimulatedUsbDevice.Super, 6)]
    [InlineData(SimulatedUsbDevice.High, 2)]
    [InlineData(SimulatedUsbDevice.Full, 2)]
    public void FiveHubsInARowAreTheMost(uint speed, int port)
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        var hub = Hub(speed);
        device.PlugIn(port, hub);
        using var driver = new RunningXhci(device, memory);
        var client = driver.Client(HubKey);
        for (var i = 1; i < 6; i++)
        {
            Assert.Equal(Status.Ok, SetHub(client, 15));
            var next = Hub(speed);
            Assert.Equal(Status.Ok, Attach(device, client, hub, i == 2 ? 15 : i, next));
            (hub, client) = (next, driver.Client(HubKey, i + 1));
            Assert.Equal((uint)i, client.Depth);
        }

        Assert.Equal(Status.NotImplemented, SetHub(client, 4));
        Assert.Equal(6, device.EnabledSlots);
        device.PullOut(port);
        driver.Until(() => device.EnabledSlots == 0);
        // What is furthest away went first.
        Assert.All(driver.Reported, each => Assert.True(each.IsRemoved));
        Assert.Equal(driver.Reported.Select(each => each.Child).Reverse(), driver.Removed);
    }

    /// <summary>With transfers under way in all of them, again and again.</summary>
    [Fact]
    public void AHubTakesWhatIsBehindItAlong()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        using var driver = new RunningXhci(device, memory);
        for (var i = 0; i < 8; i++)
        {
            var hub = Hub(SimulatedUsbDevice.High);
            device.PlugIn(3, hub);
            var client = driver.Client(HubKey);
            client.Receive(HubIn, 1);
            Assert.Equal(Status.Ok, SetHub(client, 4));
            Assert.Equal(Status.Ok, Attach(device, client, hub, 1, Keyboard()));
            Assert.Equal(Status.Ok, Attach(device, client, hub, 4, Stick(SimulatedUsbDevice.High)));
            var (keys, disk) = (driver.Client(KeyboardKey), driver.Client(StickKey));
            keys.Receive(KeyboardIn, 8);
            disk.Receive(StickIn, 65_536);
            device.PullOut(3);
            driver.Until(() => device.EnabledSlots == 0);
            Assert.Equal(Status.DeviceRemoved, keys.Usb.NextEnded(out _, out _, out _, out _));
            Assert.Equal(Status.DeviceRemoved, disk.Usb.NextEnded(out _, out _, out _, out _));
            Assert.Equal(Status.DeviceRemoved, client.Usb.DetachPort(1));
        }

        Assert.Equal(1, device.Starts);
    }

    [Fact]
    public void ADeviceBehindAHubCanBeReplugged()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        var hub = Hub(SimulatedUsbDevice.High);
        device.PlugIn(3, hub);
        using var driver = new RunningXhci(device, memory);
        var client = driver.Client(HubKey);
        Assert.Equal(Status.Ok, SetHub(client, 4));
        for (var i = 1; i <= 5; i++)
        {
            Assert.Equal(Status.Ok, Attach(device, client, hub, 2, Keyboard()));
            var keys = driver.Client(KeyboardKey);
            keys.Receive(KeyboardIn, 8);
            device.Act(() => hub.Children.Remove(2));
            // Not every time does its driver say that it went before the next one came.
            if (i % 2 == 0)
                continue;
            Assert.Equal(Status.Ok, client.Usb.DetachPort(2));
            Assert.Equal(Status.Ok, client.HubResult());
            driver.See("port 3.2: the device is gone", (i + 1) / 2);
            Assert.Equal(1, device.EnabledSlots);
        }
    }

    /// <summary>Its driver is killed: the next one finds nothing behind the hub, and starts anew.</summary>
    [Fact]
    public void ANewDriverOfAHubStartsAnew()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        var hub = Hub(SimulatedUsbDevice.High);
        device.PlugIn(3, hub);
        using var driver = new RunningXhci(device, memory);
        var client = driver.Client(HubKey);
        Assert.Equal(Status.Ok, SetHub(client, 4));
        Assert.Equal(Status.Ok, Attach(device, client, hub, 2, Keyboard()));
        // It ends while it has the address.
        Assert.Equal(Status.Ok, client.Usb.ReserveAddress(1));
        Assert.Equal(Status.Ok, client.HubResult());
        client = driver.Client(HubKey);
        driver.Until(() => device.EnabledSlots == 1);
        device.PlugIn(1, Keyboard());
        driver.See("port 1: 0627:0001, full speed");
        Assert.Equal(Status.Ok, SetHub(client, 4));
        Assert.Equal(Status.Ok, Attach(device, client, hub, 2, Keyboard()));
        driver.See("port 3.2: 0627:0001, full speed", 2);
    }

    /// <summary>One device at a time is without an address, whoever resets the ports.</summary>
    [Fact]
    public void TheAddressIsHadByOneAtATime()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        var (one, two) = (Hub(SimulatedUsbDevice.High), Hub(SimulatedUsbDevice.High));
        device.PlugIn(3, one);
        using var driver = new RunningXhci(device, memory);
        var first = driver.Client(HubKey);
        device.PlugIn(4, two);
        var second = driver.Client(HubKey, 2);
        Assert.Equal(Status.Ok, SetHub(first, 4));
        Assert.Equal(Status.Ok, SetHub(second, 4));
        Assert.Equal(Status.Ok, first.Usb.ReserveAddress(1));
        Assert.Equal(Status.Ok, first.HubResult());
        Assert.Equal(Status.Ok, second.Usb.ReserveAddress(1));
        device.PlugIn(1, Stick(SimulatedUsbDevice.High));
        Thread.Sleep(150);
        Assert.Equal(Status.WouldBlock, second.Usb.HubResult(out _));
        // It asks for no more until it had its answer.
        Assert.Equal(Status.WouldBlock, second.Usb.DetachPort(1));
        Assert.DoesNotContain(driver.Lines, line => line.StartsWith("port 1:", StringComparison.Ordinal));

        Plug(device, one, 1, Keyboard());
        Assert.Equal(Status.Ok, first.Usb.AttachPort(1, UsbSpeed.Full));
        Assert.Equal(Status.Ok, first.HubResult());
        Assert.Equal(Status.Ok, second.HubResult());
        Plug(device, two, 1, Keyboard());
        Assert.Equal(Status.Ok, second.Usb.AttachPort(1, UsbSpeed.Full));
        Assert.Equal(Status.Ok, second.HubResult());
        driver.See("port 1: 46f4:0001, high speed");
        // Without it a port is not attached, and it does not last for ever.
        Assert.Equal(Status.Ok, first.Usb.AttachPort(2, UsbSpeed.Full));
        Assert.Equal(Status.InvalidArgument, first.HubResult());
        Assert.Equal(Status.Ok, first.Usb.ReserveAddress(2));
        Assert.Equal(Status.Ok, first.HubResult());
        driver.Skipped = IUsbInterface.AddressMilliseconds + 1;
        Assert.Equal(Status.Ok, second.Usb.ReserveAddress(1));
        Assert.Equal(Status.Ok, second.HubResult());
        // Whoever has it may ask again.
        Assert.Equal(Status.Ok, second.Usb.ReserveAddress(1));
        Assert.Equal(Status.Ok, second.HubResult());
        Assert.Equal(Status.Ok, first.Usb.AttachPort(2, UsbSpeed.Full));
        Assert.Equal(Status.InvalidArgument, first.HubResult());
    }

    [Theory]
    [InlineData(SimulatedUsbDevice.Full, UsbSpeed.High)]
    [InlineData(SimulatedUsbDevice.High, UsbSpeed.Super)]
    [InlineData(SimulatedUsbDevice.Super, UsbSpeed.Full)]
    [InlineData(SimulatedUsbDevice.High, UsbSpeed.None)]
    [InlineData(SimulatedUsbDevice.Super, (UsbSpeed)77)]
    public void AFalseClaimIsRefused(uint speed, UsbSpeed claimed)
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        device.PlugIn(speed == SimulatedUsbDevice.Super ? 6 : 2, Hub(speed));
        using var driver = new RunningXhci(device, memory);
        var client = driver.Client(HubKey);
        var possible = speed == SimulatedUsbDevice.Super ? UsbSpeed.Super : UsbSpeed.Full;
        // Before it is a hub, it has no ports.
        client.Usb.ReserveAddress(1);
        Assert.Equal(Status.InvalidArgument, client.HubResult());
        client.Usb.DetachPort(1);
        Assert.Equal(Status.InvalidArgument, client.HubResult());
        Assert.Equal(Status.InvalidArgument, SetHub(client, 0));
        Assert.Equal(Status.InvalidArgument, SetHub(client, 256));
        Assert.Equal(Status.InvalidArgument, SetHub(client, 4, 4));
        Assert.Equal(Status.Ok, SetHub(client, 4));
        client.Usb.ReserveAddress(5);
        Assert.Equal(Status.InvalidArgument, client.HubResult());
        client.Usb.ReserveAddress(1);
        Assert.Equal(Status.Ok, client.HubResult());
        foreach (var (port, said) in new[] { (0u, possible), (5u, possible), (uint.MaxValue, possible), (1u, claimed), (2u, possible) })
        {
            client.Usb.AttachPort(port, said);
            Assert.Equal(Status.InvalidArgument, client.HubResult());
        }

        // Nothing is there, whatever it says.
        client.Usb.AttachPort(1, possible);
        Assert.Equal(Status.DeviceError, client.HubResult());
        Assert.Equal(1, device.EnabledSlots);
        Assert.Equal(1, device.Starts);
    }

    /// <summary>Several interfaces, one of them a hub's: it could not be told whose requests to the device are.</summary>
    [Fact]
    public void AHubIsNothingElseBesides()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        device.PlugIn(2, Hub(SimulatedUsbDevice.High).With(3, 1, 1, (0x82, 3, 8, 4)));
        using var driver = new RunningXhci(device, memory);
        Assert.Equal(Status.MissingRights, driver.Client(HubKey).Usb.SetHub(4, 0));
    }

    private static Status SetHub(UsbClient hub, uint ports, uint thinkTime = 0)
    {
        Assert.Equal(Status.Ok, hub.Usb.SetHub(ports, thinkTime));
        return hub.HubResult();
    }

    private static void Plug(SimulatedXhci device, SimulatedUsbDevice hub, int port, SimulatedUsbDevice what) => device.Act(() =>
    {
        hub.Children[port] = what;
        what.Reset();
    });

    // As a hub's driver does it.
    private static Status Attach(SimulatedXhci device, UsbClient client, SimulatedUsbDevice hub, int port, SimulatedUsbDevice what)
    {
        Assert.Equal(Status.Ok, client.Usb.ReserveAddress((uint)port));
        Assert.Equal(Status.Ok, client.HubResult());
        Plug(device, hub, port, what);
        Assert.Equal(Status.Ok, client.Usb.AttachPort((uint)port, (UsbSpeed)what.Speed));
        return client.HubResult();
    }
}
