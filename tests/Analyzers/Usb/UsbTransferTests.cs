using DotOS.Abi;
using DotOS.Drivers.Usb.Host;
using DotOS.Drivers.Usb.Xhci;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Sdk.Testing;
using DotOS.Tests.Analyzers.Block;
using Xunit;
using static DotOS.Tests.Analyzers.Usb.UsbSamples;

namespace DotOS.Tests.Analyzers.Usb;

/// <summary>What a class driver can do with its interface (#82), through the real messages and the <c>xhci</c> driver, down to a simulated controller.</summary>
[Collection(BlockCollection.Name)]
public sealed class UsbTransferTests
{
    private const string StickKey = "usb-class:08:06:50";
    private const string KeyboardKey = "usb-class:03:01:01";
    private const ulong ClassToInterface = 0x21;

    /// <summary>What was asked for before is done after, on both kinds of port, and what is asked for meanwhile waits.</summary>
    [Fact]
    public void ADeviceGoesOnAfterTheMachineSlept()
    {
        var memory = new HostMemory();
        var controller = new SimulatedXhci(memory);
        using var driver = new RunningXhci(controller, memory);
        SimulatedUsbDevice[] sticks = [Stick(SimulatedUsbDevice.High), Stick()];
        (sticks[0].Serial, sticks[1].Serial) = ("one", "two");
        controller.PlugIn(1, sticks[0]);
        var first = driver.Client("usb-class:08:06:50");
        controller.PlugIn(5, sticks[1]);
        var second = driver.Client("usb-class:08:06:50", 2);
        for (var i = 1; i <= 5; i++)
        {
            foreach (var (client, stick) in new[] { (first, sticks[0]), (second, sticks[1]) })
                client.Receive(StickIn, 512);
            driver.Sleep(() => first.Send(StickOut, [(byte)i]));
            controller.Act(() =>
            {
                foreach (var stick in sticks)
                    stick.Endpoints[StickIn].ToSend.Enqueue([1, (byte)i]);
            });
            driver.See("port [15]: the device is back", 2 * i);
            controller.Stir();
            var ends = new[] { first.Next(), first.Next(), second.Next() };
            Assert.All(ends, each => Assert.Equal(Status.Ok, each.Result));
            Assert.Equal([1, (byte)i], ends[2].Data);
            Assert.Equal([(byte)i], sticks[0].Endpoints[StickOut].Received[^1]);
        }

        Assert.Empty(driver.Removed);
        Assert.Equal(6, controller.Starts);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(1, false)]
    [InlineData(5, true)]
    public void AnotherOfTheSameKindIsNotTakenForIt(int port, bool isSwapped)
    {
        var memory = new HostMemory();
        var controller = new SimulatedXhci(memory);
        using var driver = new RunningXhci(controller, memory);
        var speed = port == 5 ? SimulatedUsbDevice.Super : SimulatedUsbDevice.High;
        var (one, other) = (Stick(speed), Stick(speed));
        (one.Serial, other.Serial) = ("one", "other");
        controller.PlugIn(port, one);
        var client = driver.Client("usb-class:08:06:50");
        client.Receive(StickIn, 512);
        driver.Sleep(() =>
        {
            controller.PullOut(port);
            if (isSwapped)
                controller.PlugIn(port, other);
        });
        driver.See($"port {port}: the device is gone");
        driver.Until(() => client.Reported.IsRemoved);
        if (!isSwapped)
            return;
        driver.Client("usb-class:08:06:50").Send(StickOut, [1]);
        driver.Until(() => other.Endpoints[StickOut].Received.Count == 1);
        Assert.Empty(one.Endpoints[StickOut].Received);
    }

    [Fact]
    public void AnInterfaceIsReportedWithItsKeysAndDescriptors()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        var keyboard = Keyboard();
        device.PlugIn(1, keyboard);
        using var driver = new RunningXhci(device, memory);
        var client = driver.Client(KeyboardKey);
        Assert.Equal(["usb:0627:0001", KeyboardKey], client.Reported.Keys);
        Assert.Equal((UsbSpeed.Full, 0u, 16u), (client.Speed, client.Depth, client.DescriptorBytes));
        Assert.Equal(Status.Ok, client.Usb.ReadDescriptors(0, out var all));
        Assert.Equal(keyboard.Configuration[9..], all);
        Assert.Equal(Status.Ok, client.Usb.ReadDescriptors(9, out var part));
        Assert.Equal(keyboard.Configuration[18..], part);
        Assert.Equal(Status.Ok, client.Usb.ReadDescriptors(uint.MaxValue, out part));
        Assert.Empty(part);
        Assert.True(keyboard.IsConfigured);
    }

    /// <summary>Of every length around those where something changes: a packet, a page, and what one transfer takes.</summary>
    [Theory]
    [InlineData(SimulatedUsbDevice.Full, false)]
    [InlineData(SimulatedUsbDevice.High, true)]
    [InlineData(SimulatedUsbDevice.Super, false)]
    public void DataArrivesAsItWasSent(uint speed, bool largeContexts)
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory, largeContexts);
        var stick = Stick(speed);
        device.PlugIn(speed == SimulatedUsbDevice.Super ? 6 : 2, stick);
        using var driver = new RunningXhci(device, memory);
        var client = driver.Client(StickKey);
        var random = new Random(82);
        foreach (var bytes in new[] { 0, 1, 31, 512, 4095, 4096, 4097, 8192, 40_000, 65_535, 65_536 })
        {
            var data = new byte[bytes];
            random.NextBytes(data);
            var sent = client.Send(StickOut, data);
            Assert.Equal((sent, Status.Ok), (client.Next() is var end ? (end.Transfer, end.Result) : default));
            Assert.Equal(data, stick.Endpoints[StickOut].Received[^1]);
            if (bytes == 0)
                continue;
            stick.Endpoints[StickIn].ToSend.Enqueue(data);
            var received = client.Receive(StickIn, bytes);
            var (transfer, result, back) = client.Next();
            Assert.Equal((received, Status.Ok), (transfer, result));
            Assert.Equal(data, back);
        }
    }

    /// <summary>A device may send less than it was asked for, wherever that ends.</summary>
    [Theory]
    [InlineData(65_536, 0)]
    [InlineData(65_536, 13)]
    [InlineData(65_536, 4096)]
    [InlineData(65_536, 20_000)]
    [InlineData(65_536, 65_535)]
    [InlineData(512, 13)]
    public void AShortAnswerIsAsLongAsItIs(int asked, int sent)
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        var stick = Stick();
        device.PlugIn(6, stick);
        using var driver = new RunningXhci(device, memory);
        var client = driver.Client(StickKey);
        var data = Enumerable.Range(1, sent).Select(i => (byte)(i * 7)).ToArray();
        stick.Endpoints[StickIn].ToSend.Enqueue(data);
        stick.Endpoints[StickIn].ToSend.Enqueue([1, 2, 3]);
        client.Receive(StickIn, asked);
        client.Receive(StickIn, asked);
        Assert.Equal(data, client.Next().Data);
        Assert.Equal([1, 2, 3], client.Next().Data);
    }

    /// <summary>Many turns of the ring, with several under way at a time; they end in order.</summary>
    [Fact]
    public void ManyTransfersKeepTheirOrder()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        var stick = Stick();
        device.PlugIn(6, stick);
        using var driver = new RunningXhci(device, memory);
        var client = driver.Client(StickKey);
        var random = new Random(5);
        var expected = new Queue<(ulong Transfer, byte[] Data)>();
        var live = PageBuffer.Live;
        for (var i = 0; i < 600; i++)
        {
            var data = new byte[random.Next(1, 65_537)];
            random.NextBytes(data);
            device.Act(() => stick.Endpoints[StickIn].ToSend.Enqueue(data));
            expected.Enqueue((client.Receive(StickIn, Math.Min(65_536, data.Length + random.Next(2) * 100)), data));
            while (expected.Count == IUsbInterface.MaxTransfers || (i == 599 && expected.Count != 0))
            {
                var (transfer, result, back) = client.Next();
                var next = expected.Dequeue();
                Assert.Equal((next.Transfer, Status.Ok), (transfer, result));
                Assert.Equal(next.Data, back);
            }
        }

        Assert.True(client.WasSignalled());
        Assert.True(PageBuffer.Live <= live + IUsbInterface.MaxTransfers);
    }

    /// <summary>A keyboard that is silent holds up neither itself nor a stick.</summary>
    [Fact]
    public void AnInterruptWaitsUntilThereIsSomething()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        var keyboard = Keyboard();
        var stick = Stick();
        device.PlugIn(1, keyboard);
        device.PlugIn(6, stick);
        using var driver = new RunningXhci(device, memory);
        var keys = driver.Client(KeyboardKey);
        var disk = driver.Client(StickKey);
        for (var i = 0; i < IUsbInterface.MaxTransfers; i++)
            keys.Receive(KeyboardIn, 8);
        Assert.Equal(Status.WouldBlock, keys.Usb.Transfer(KeyboardIn, 8, UsbClient.Memory([], 8), out _));
        disk.Send(StickOut, [1, 2, 3]);
        Assert.Equal(Status.Ok, disk.Next().Result);
        Assert.Equal(Status.WouldBlock, keys.Usb.NextEnded(out _, out _, out _, out _));
        for (byte i = 0; i < 20; i++)
        {
            device.Act(() => keyboard.Endpoints[KeyboardIn].ToSend.Enqueue([0, 0, i, 0, 0, 0, 0, 0]));
            device.Stir();
            Assert.Equal([0, 0, i, 0, 0, 0, 0, 0], keys.Next().Data);
            keys.Receive(KeyboardIn, 8);
        }
    }

    [Fact]
    public void RequestsGoBothWays()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        var keyboard = Keyboard();
        var written = new List<byte[]>();
        var report = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();
        keyboard.OnRequest = (setup, data) =>
        {
            written.Add(data);
            return (setup & 0xFFFF) == 0x0681 ? report : [];
        };
        device.PlugIn(1, keyboard);
        using var driver = new RunningXhci(device, memory);
        var client = driver.Client(KeyboardKey);
        // The report descriptor, more of it than there is; one light; and one without data.
        Assert.Equal(Status.Ok, client.Ask(0x81 | 6 << 8 | 0x2200_0000UL | 6000UL << 48, [], out _));
        Assert.Equal(Status.Ok, client.Ask(ClassToInterface | 9 << 8 | 0x0200_0000 | 1UL << 48, [5], out _));
        Assert.Equal(Status.Ok, client.Ask(ClassToInterface | 0x0A << 8, [], out _));
        Assert.Equal(report, client.Next().Data);
        Assert.Equal(Status.Ok, client.Next().Result);
        Assert.Equal(Status.Ok, client.Next().Result);
        Assert.Equal([[], [5], []], written);
    }

    /// <summary>A refused request does not stand in the way of the next.</summary>
    [Fact]
    public void ARefusedRequestIsOnlyThat()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        var keyboard = Keyboard();
        keyboard.OnRequest = (setup, _) => (byte)(setup >> 8) == 1 ? null : [9];
        device.PlugIn(1, keyboard);
        using var driver = new RunningXhci(device, memory);
        var client = driver.Client(KeyboardKey);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(Status.Ok, client.Ask(0xA1 | 1 << 8 | 4UL << 48, [], out _));
            Assert.Equal(Status.Ok, client.Ask(0xA1 | 2 << 8 | 4UL << 48, [], out _));
            Assert.Equal(Status.Ok, client.Ask(0x21 | 1 << 8, [], out _));
            Assert.Equal(Status.DeviceError, client.Next().Result);
            Assert.Equal([9], client.Next().Data);
            Assert.Equal(Status.DeviceError, client.Next().Result);
        }
    }

    /// <summary>After a halt nothing goes until the driver clears it, and then both sides start afresh.</summary>
    [Theory]
    [InlineData(false, Status.DeviceError)]
    [InlineData(true, Status.TimedOut)]
    public void AHaltedEndpointWaitsForItsDriver(bool isNoAnswer, Status expected)
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        var stick = Stick();
        device.PlugIn(6, stick);
        using var driver = new RunningXhci(device, memory);
        var client = driver.Client(StickKey);
        stick.Endpoints[StickIn].ToSend.Enqueue([1]);
        client.Receive(StickIn, 512);
        Assert.Equal([1], client.Next().Data);

        client.Receive(StickIn, 512);
        client.Receive(StickIn, 512);
        device.Act(() => (stick.Endpoints[StickIn].IsHalted, stick.Endpoints[StickIn].FailsOnce) = (!isNoAnswer, isNoAnswer));
        // It says so when it is asked the next time.
        device.Act(() => stick.Endpoints[StickIn].ToSend.Enqueue([2]));
        device.Stir();
        Assert.Equal(expected, client.Next().Result);
        Assert.Equal(expected, client.Next().Result);
        client.Receive(StickIn, 512);
        Assert.Equal(expected, client.Next().Result);
        // The other way still works.
        client.Send(StickOut, [7]);
        Assert.Equal(Status.Ok, client.Next().Result);

        Assert.Equal(Status.Ok, client.Usb.ClearHalt(StickIn));
        client.Receive(StickIn, 512);
        Assert.Equal([2], client.Next().Data);
        Assert.Single(stick.Requests, setup => (setup & 0xFFFF_FFFF) == 0x0000_0102 && (byte)(setup >> 32) == StickIn);
    }

    /// <summary>As a stick's driver does after a transfer went wrong: both sides count from the start again.</summary>
    [Fact]
    public void AnEndpointThatWasNotHaltedCanBeClearedToo()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        var stick = Stick();
        device.PlugIn(6, stick);
        using var driver = new RunningXhci(device, memory);
        var client = driver.Client(StickKey);
        for (byte i = 0; i < 5; i++)
        {
            client.Send(StickOut, [i]);
            Assert.Equal(Status.Ok, client.Next().Result);
            client.Usb.ClearHalt(StickOut);
            client.Usb.ClearHalt(StickIn);
        }

        client.Receive(StickIn, 13);
        client.Usb.ClearHalt(StickIn);
        Assert.Equal(Status.TimedOut, client.Next().Result);
    }

    [Fact]
    public void WhatIsGivenUpEndsAndTheNextGoesOn()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        var keyboard = Keyboard();
        device.PlugIn(1, keyboard);
        using var driver = new RunningXhci(device, memory);
        var client = driver.Client(KeyboardKey);
        for (byte i = 0; i < 5; i++)
        {
            client.Receive(KeyboardIn, 8);
            client.Receive(KeyboardIn, 8);
            Assert.Equal(Status.Ok, client.Usb.GiveUp(KeyboardIn));
            client.Receive(KeyboardIn, 8);
            Assert.Equal(Status.TimedOut, client.Next().Result);
            Assert.Equal(Status.TimedOut, client.Next().Result);
            device.Act(() => keyboard.Endpoints[KeyboardIn].ToSend.Enqueue([i]));
            device.Stir();
            Assert.Equal([i], client.Next().Data);
        }
    }

    [Fact]
    public void ARequestThatHangsCanBeGivenUp()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        var keyboard = Keyboard();
        keyboard.OnRequest = (_, _) => [1];
        device.PlugIn(1, keyboard);
        using var driver = new RunningXhci(device, memory);
        var client = driver.Client(KeyboardKey);
        device.Act(() => keyboard.IsSilent = true);
        client.Ask(0xA1 | 1 << 8 | 4UL << 48, [], out _);
        client.Ask(0xA1 | 1 << 8 | 4UL << 48, [], out _);
        Thread.Sleep(20);
        Assert.Equal(Status.WouldBlock, client.Usb.NextEnded(out _, out _, out _, out _));
        client.Usb.GiveUp(0);
        Assert.Equal(Status.TimedOut, client.Next().Result);
        Assert.Equal(Status.TimedOut, client.Next().Result);
        device.Act(() => keyboard.IsSilent = false);
        client.Ask(0xA1 | 1 << 8 | 4UL << 48, [], out _);
        Assert.Equal([1], client.Next().Data);
    }

    /// <summary>Its driver is restarted: what the old one began is gone, and the memory with it.</summary>
    [Fact]
    public void ANewDriverStartsAnew()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        var stick = Stick();
        device.PlugIn(6, stick);
        using var driver = new RunningXhci(device, memory);
        var old = driver.Client(StickKey);
        for (var i = 0; i < 4; i++)
            old.Receive(StickIn, 4096);
        old.Send(StickOut, [1]);
        driver.Until(() => stick.Endpoints[StickOut].Received.Count == 1);
        device.Act(() => stick.Endpoints[StickOut].IsHalted = true);
        old.Send(StickOut, [2]);
        var client = driver.Client(StickKey);
        for (var i = 0; i < IUsbInterface.MaxTransfers - 1; i++)
            client.Receive(StickIn, 13);
        client.Send(StickOut, [3]);
        Assert.Equal(Status.Ok, client.Next().Result);
        device.Act(() => stick.Endpoints[StickIn].ToSend.Enqueue([4]));
        device.Stir();
        Assert.Equal([4], client.Next().Data);
        Assert.Equal(Status.WouldBlock, client.Usb.NextEnded(out _, out _, out _, out _));
        Assert.Equal([[1], [3]], stick.Endpoints[StickOut].Received);
    }

    [Fact]
    public void ADeviceThatGoesEndsEverything()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        device.PlugIn(6, Stick());
        using var driver = new RunningXhci(device, memory);
        var client = driver.Client(StickKey);
        client.Receive(StickIn, 65_536);
        client.WasSignalled();
        device.PullOut(6);
        driver.Until(() => client.WasSignalled());
        Assert.Equal(Status.DeviceRemoved, client.Usb.NextEnded(out _, out _, out _, out _));
        Assert.Equal(Status.DeviceRemoved, client.Usb.Transfer(StickIn, 13, UsbClient.Memory([], 13), out _));
        Assert.Equal(Status.DeviceRemoved, client.Usb.Request(0x80, default, out _));
        Assert.Equal(Status.DeviceRemoved, client.Usb.Open(default, 1, out _, out _, out _));
        driver.Until(() => device.EnabledSlots == 0);
        device.PlugIn(6, Stick());
        client = driver.Client(StickKey);
        client.Send(StickOut, [1]);
        Assert.Equal(Status.Ok, client.Next().Result);
    }

    /// <summary>The controller breaks down with transfers under way: everybody is told, and gets the devices back.</summary>
    [Fact]
    public void AControllerThatFailsLosesItsDevicesForAMoment()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        device.PlugIn(6, Stick());
        using var driver = new RunningXhci(device, memory);
        for (var i = 0; i < 3; i++)
        {
            var reported = driver.Find(StickKey);
            var client = new UsbClient(reported, driver);
            client.Receive(StickIn, 65_536);
            client.Send(StickOut, new byte[5000]);
            Assert.Equal(Status.Ok, client.Next().Result);
            device.Fail();
            driver.Until(() => client.Usb.NextEnded(out _, out _, out _, out _) == Status.DeviceRemoved);
            driver.Until(() => reported.IsRemoved);         // a moment later, or the next round finds this one again
        }
    }

    public static TheoryData<ulong, bool> Requests => new()
    {
        { 0x80 | 6 << 8 | 0x0100_0000, true },              // the device's descriptor, which is no secret
        { 0x80 | 0 << 8, true },
        { 0x81 | 6 << 8 | 0x2200_0000UL | 1UL << 32, true },
        { 0x81 | 6 << 8 | 0x2200_0000UL, false },           // another interface's
        { 0x21 | 9 << 8 | 1UL << 32, true },
        { 0x21 | 9 << 8, false },
        { 0xA1 | 1 << 8 | 2UL << 32, false },
        { 0x82 | 0UL << 8 | 0x82UL << 32, true },
        { 0x82 | 0UL << 8 | 0x81UL << 32, false },          // another interface's endpoint
        { 0x02 | 1 << 8 | 0x82UL << 32, false },            // what ClearHalt is for
        { 0x00 | 5 << 8 | 7 << 16, false },                 // its address
        { 0x00 | 9 << 8 | 1 << 16, false },                 // its configuration
        { 0x00 | 3 << 8 | 1 << 16, false },
        { 0x01 | 11 << 8 | 1 << 16 | 1UL << 32, false },    // another setting
        { 0x20 | 0 << 8, false },                           // to the whole device, which has another interface
        { 0x40 | 0xA0 << 8, false },
        { 0x23 | 3 << 8, false },
        { 0x60 | 1 << 8 | 1UL << 32, false },               // a reserved kind
        { 0x9F | 6 << 8, false },                           // to nobody
    };

    [Theory]
    [MemberData(nameof(Requests))]
    public void OnlyWhatConcernsTheInterfaceIsAskedOfTheDevice(ulong setup, bool isAllowed)
    {
        var configuration = UsbConfiguration.Read(Keyboard().With(3, 1, 2, (0x82, 3, 8, 10)).Configuration, UsbSpeed.Full)!;
        Assert.Equal(isAllowed, UsbRequest.IsAllowed(setup, configuration.Interfaces[1], isOnly: false));
    }

    [Fact]
    public void AMistakeIsRefusedAtOnce()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        device.PlugIn(1, Keyboard().With(3, 1, 2, (0x82, 3, 8, 10)));
        using var driver = new RunningXhci(device, memory);
        var client = driver.Client("usb-class:03:01:02");
        var usb = client.Usb;
        var live = PageBuffer.Live;
        Assert.Equal(Status.InvalidArgument, usb.Transfer(KeyboardIn, 8, UsbClient.Memory([], 8), out _));
        Assert.Equal(Status.InvalidArgument, usb.Transfer(0, 8, UsbClient.Memory([], 8), out _));
        Assert.Equal(Status.InvalidArgument, usb.Transfer(0x82, 0, UsbClient.Memory([], 8), out _));
        Assert.Equal(Status.InvalidArgument, usb.Transfer(0x82, 8, default, out _));
        Assert.Equal(Status.InvalidArgument, usb.Transfer(0x82, 4097, UsbClient.Memory([], 8), out _));
        Assert.Equal(Status.InvalidArgument, usb.Transfer(0x82, 65_537, UsbClient.Memory([], 70_000), out _));
        Assert.Equal(Status.InvalidArgument, usb.Request(0x81 | 6 << 8 | 1UL << 32 | 4097UL << 48, UsbClient.Memory([], 8), out _));
        Assert.Equal(Status.MissingRights, usb.Request(5 << 8 | 7 << 16, UsbClient.Memory([], 8), out _));
        Assert.Equal(Status.InvalidArgument, usb.GiveUp(KeyboardIn));
        Assert.Equal(Status.InvalidArgument, usb.ClearHalt(0));
        Assert.Equal(Status.MissingRights, usb.SetHub(4, 0));
        Assert.Equal(Status.MissingRights, usb.ReserveAddress(1));
        Assert.Equal(Status.MissingRights, usb.AttachPort(1, UsbSpeed.Full));
        // Before it is opened there is nothing to signal.
        var other = driver.Reported.Single(each => each.Keys.Contains(KeyboardKey));
        Assert.Equal(Status.InvalidArgument, new UsbInterfaceProxy(other.Endpoint).Transfer(KeyboardIn, 8, UsbClient.Memory([], 8), out _));
        Assert.True(PageBuffer.Live <= live);
    }

    /// <summary>Without memory a transfer ends at once, and works again once there is some.</summary>
    [Fact]
    public void WithoutMemoryATransferFails()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        var stick = Stick();
        device.PlugIn(6, stick);
        using var driver = new RunningXhci(device, memory);
        var client = driver.Client(StickKey);
        driver.PagesLeft = 0;
        var isRefused = false;
        for (var i = 0; i < 4; i++)
            client.Receive(StickIn, 65_536);
        driver.Until(() => isRefused |= client.Usb.NextEnded(out _, out var result, out _, out _) == Status.Ok && result == Status.QuotaExceeded);
        driver.PagesLeft = int.MaxValue;
        client.Send(StickOut, new byte[65_536]);
        Assert.True(isRefused);
        while (client.Next().Result == Status.QuotaExceeded)
        {
        }

        Assert.Single(stick.Endpoints[StickOut].Received);
    }

    public static TheoryData<string> Defects => ["length", "none", "refused", "bandwidth", "large", "full"];

    /// <summary>A device that cannot be set up has no drivers, and does no harm.</summary>
    [Theory]
    [MemberData(nameof(Defects))]
    public void ADeviceThatCannotBeConfiguredIsLeftAlone(string defect)
    {
        var bad = Stick();
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        using var driver = new RunningXhci(device, memory);
        switch (defect)
        {
            case "length":
                bad.Configuration[9] = 200;
                break;
            case "none":
                bad.Configuration = [9, 2, 9];
                break;
            case "refused":
                bad.Configuration[5] = 0;
                break;
            case "bandwidth":
                device.Fault = XhciFault.NoBandwidth;
                break;
            case "large":
                (bad.Configuration[2], bad.Configuration[3]) = (0x01, 0x10);
                break;
            default:
                driver.IsFull = true;
                break;
        }

        device.PlugIn(6, bad);
        driver.See(defect == "full" ? "port 6: could not report interface 0: .*" : "port 6: the device does not work: .*; leaving it alone");
        Assert.Empty(driver.Reported);
        driver.IsFull = false;
        device.Fault = XhciFault.None;
        device.PlugIn(1, Keyboard());
        driver.Client(KeyboardKey);
    }
}
