using System.Security.Cryptography;
using DotOS.Abi;
using DotOS.Drivers.Usb.Dwc2;
using DotOS.Interfaces;
using DotOS.Sdk.Testing;
using DotOS.Tests.Analyzers.Block;
using Xunit;
using static DotOS.Tests.Analyzers.Usb.UsbSamples;

namespace DotOS.Tests.Analyzers.Usb;

/// <summary>The <c>dwc2</c> driver (#132) against a simulated controller.</summary>
[Collection(BlockCollection.Name)]
public sealed class Dwc2Tests
{
    private const string KeyboardKey = "usb-class:03:01:01";
    private const string StickKey = "usb-class:08:06:50";

    [Theory]
    [InlineData(SimulatedUsbDevice.Low, "low")]
    [InlineData(SimulatedUsbDevice.Full, "full")]
    [InlineData(SimulatedUsbDevice.High, "high")]
    public void WhatComesAndGoesOnThePortIsFound(uint speed, string name)
    {
        using var bus = new Bus();
        for (var i = 1; i <= 3; i++)
        {
            bus.Controller.PlugIn(Keyboard(speed));
            bus.Driver.See($"port 1: 0627:0001, {name} speed", i);
            bus.Controller.PullOut();
            bus.Driver.See("port 1: the device is gone", i);
        }

        Assert.Equal(1, bus.Controller.Resets);
        Assert.All(bus.Driver.AskedForLow, Assert.True);
    }

    [Theory]
    [InlineData(SimulatedUsbDevice.Full)]
    [InlineData(SimulatedUsbDevice.High)]
    public void DataArrivesAsItWasSent(uint speed)
    {
        using var bus = new Bus();
        var stick = Stick(speed);
        bus.Controller.PlugIn(stick);
        var client = bus.Driver.Client(StickKey);
        foreach (var bytes in (int[])[1, 64, 511, 512, 513, 4096, 4097, 12_345, 65_536])
        {
            var data = RandomNumberGenerator.GetBytes(bytes);
            var sent = client.Send(StickOut, data);
            Assert.Equal((sent, Status.Ok, 0), Head(client.Next()));
            Assert.Equal(data, stick.Endpoints[StickOut].Received.SelectMany(each => each));
            stick.Endpoints[StickOut].Received.Clear();

            stick.Endpoints[StickIn].ToSend.Enqueue(data);
            client.Receive(StickIn, bytes);
            Assert.Equal(data, client.Next().Data);
        }

        // Less than was asked for ends it, also nothing at all.
        foreach (var bytes in (int[])[700, 0, 13])
        {
            var data = RandomNumberGenerator.GetBytes(bytes);
            stick.Endpoints[StickIn].ToSend.Enqueue(data);
            client.Receive(StickIn, 8192);
            Assert.Equal(data, client.Next().Data);
        }

        client.Send(StickOut, []);
        Assert.Equal(Status.Ok, client.Next().Result);

        static (ulong, Status, int) Head((ulong Transfer, Status Result, byte[] Data) end) => (end.Transfer, end.Result, 0);
    }

    /// <summary>Transfers of one endpoint keep their order, and those of another do not wait for them.</summary>
    [Fact]
    public void ADeviceThatHasNothingToSayHoldsUpNobodyElse()
    {
        using var bus = new Bus();
        var stick = Stick(SimulatedUsbDevice.High);
        bus.Controller.PlugIn(stick);
        var client = bus.Driver.Client(StickKey);
        ulong[] waiting = [client.Receive(StickIn, 512), client.Receive(StickIn, 512)];
        var sent = client.Send(StickOut, [1, 2, 3]);
        Assert.Equal(sent, client.Next().Transfer);
        bus.Controller.Act(() =>
        {
            stick.Endpoints[StickIn].ToSend.Enqueue([4]);
            stick.Endpoints[StickIn].ToSend.Enqueue([5]);
        });
        var (first, second) = (client.Next(), client.Next());
        Assert.Equal((waiting[0], waiting[1]), (first.Transfer, second.Transfer));
        Assert.Equal<byte>([4, 5], first.Data.Concat(second.Data));
    }

    /// <summary>There are eight channels. Bulk endpoints that wait leave some for the rest.</summary>
    [Fact]
    public void MoreEndpointsThanChannelsWork()
    {
        using var bus = new Bus();
        var device = new SimulatedUsbDevice(0x1234, 1, SimulatedUsbDevice.High, 64);
        for (byte i = 1; i <= 12; i++)
            device.With(0xFF, i, 0, ((byte)(0x80 | i), 2, 512, 0));
        bus.Controller.PlugIn(device);
        UsbClient[] clients = [.. Enumerable.Range(1, 12).Select(i => bus.Driver.Client($"usb-class:ff:{i:x2}:00"))];
        for (var i = 0; i < clients.Length; i++)
            clients[i].Receive((byte)(0x81 + i), 512);
        bus.Driver.Until(() => bus.Controller.BusyChannels == SimulatedDwc2.Channels - 2);
        Assert.Equal(Status.Ok, clients[11].Ask(0x0012_0000_0100_0680, [], out _));
        Assert.Equal(18, clients[11].Next().Data.Length);
        // All get their turn as others end.
        bus.Controller.Act(() =>
        {
            for (byte i = 1; i <= 12; i++)
                device.Endpoints[(byte)(0x80 | i)].ToSend.Enqueue([i]);
        });
        for (var i = 0; i < clients.Length; i++)
            Assert.Equal([(byte)(i + 1)], clients[i].Next().Data);
    }

    [Fact]
    public void AnInterruptEndpointIsAskedAgainUntilItHasSomething()
    {
        using var bus = new Bus();
        var keyboard = Keyboard();
        bus.Controller.PlugIn(keyboard);
        var client = bus.Driver.Client(KeyboardKey);
        for (byte i = 0; i < 5; i++)
        {
            client.Receive(KeyboardIn, 8);
            Thread.Sleep(20);
            bus.Controller.Act(() => keyboard.Endpoints[KeyboardIn].ToSend.Enqueue([i, 0, 0, 0, 0, 0, 0, 0]));
            Assert.Equal(i, client.Next().Data[0]);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AFewErrorsAreRepeated(int errors)
    {
        using var bus = new Bus();
        var stick = Stick(SimulatedUsbDevice.High);
        bus.Controller.PlugIn(stick);
        var client = bus.Driver.Client(StickKey);
        var data = RandomNumberGenerator.GetBytes(5000);
        bus.Controller.Act(() => (bus.Controller.Errors[(stick, StickOut)], bus.Controller.Errors[(stick, StickIn)]) = (errors, errors));
        client.Send(StickOut, data);
        Assert.Equal(Status.Ok, client.Next().Result);
        Assert.Equal(data, stick.Endpoints[StickOut].Received.SelectMany(each => each));
        stick.Endpoints[StickIn].ToSend.Enqueue(data);
        client.Receive(StickIn, 5000);
        Assert.Equal(data, client.Next().Data);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnEndpointThatFailsWorksAgainOnceItIsCleared(bool isStall)
    {
        using var bus = new Bus();
        var stick = Stick(SimulatedUsbDevice.High);
        bus.Controller.PlugIn(stick);
        var client = bus.Driver.Client(StickKey);
        client.Send(StickOut, [1]);
        Assert.Equal(Status.Ok, client.Next().Result);
        bus.Controller.Act(() =>
        {
            stick.Endpoints[StickOut].IsHalted = isStall;
            bus.Controller.Errors[(stick, StickOut)] = isStall ? 0 : 3;
        });
        client.Send(StickOut, [2]);
        Assert.Equal(isStall ? Status.DeviceError : Status.TimedOut, client.Next().Result);
        client.Send(StickOut, [3]);
        Assert.NotEqual(Status.Ok, client.Next().Result);
        Assert.Equal(Status.Ok, client.Usb.ClearHalt(StickOut));
        client.Send(StickOut, [4]);
        Assert.Equal(Status.Ok, client.Next().Result);
        Assert.Equal([1, 4], stick.Endpoints[StickOut].Received.SelectMany(each => each));
    }

    [Fact]
    public void MoreThanWasAskedForIsAnError()
    {
        using var bus = new Bus();
        var stick = Stick(SimulatedUsbDevice.High);
        bus.Controller.PlugIn(stick);
        var client = bus.Driver.Client(StickKey);
        stick.Endpoints[StickIn].ToSend.Enqueue(new byte[100]);
        client.Receive(StickIn, 13);
        var (_, result, data) = client.Next();
        Assert.Equal((Status.TimedOut, 0), (result, data.Length));
    }

    /// <summary>What was given up does not come later, and both sides still agree on the next packet.</summary>
    [Fact]
    public void ATransferCanBeGivenUp()
    {
        using var bus = new Bus();
        var stick = Stick(SimulatedUsbDevice.High);
        bus.Controller.PlugIn(stick);
        var client = bus.Driver.Client(StickKey);
        stick.Endpoints[StickIn].ToSend.Enqueue([1]);
        client.Receive(StickIn, 512);
        Assert.Equal([1], client.Next().Data);
        client.Receive(StickIn, 512);
        bus.Driver.Until(() => bus.Controller.BusyChannels == 1);
        Assert.Equal(Status.Ok, client.Usb.GiveUp(StickIn));
        Assert.Equal(Status.TimedOut, client.Next().Result);
        stick.Endpoints[StickIn].ToSend.Enqueue([2]);
        client.Receive(StickIn, 512);
        Assert.Equal([2], client.Next().Data);
    }

    /// <summary>Until it is reset it may write to memory that it was given. Then the device is found again.</summary>
    [Fact]
    public void AControllerWhoseChannelDoesNotStopIsReset()
    {
        using var bus = new Bus();
        bus.Controller.PlugIn(Stick(SimulatedUsbDevice.High));
        var client = bus.Driver.Client(StickKey);
        client.Receive(StickIn, 512);
        bus.Driver.Until(() => bus.Controller.BusyChannels == 1);
        bus.Controller.Fault = Dwc2Fault.ChannelHangs;
        client.Usb.GiveUp(StickIn);
        bus.Driver.See("a channel does not stop");
        bus.Driver.See("the controller failed; resetting it");
        bus.Driver.See("port 1: 46f4:0001, high speed", 2);
        Assert.Equal(Status.DeviceRemoved, client.Usb.NextEnded(out _, out _, out _, out _));
        Assert.Equal(2, bus.Controller.Resets);
        Assert.Equal(StickOut, bus.Driver.Client(StickKey).Send(StickOut, [1]) == 0 ? 0 : StickOut);
    }

    [Fact]
    public void ADeviceThatIsPulledOutTakesItsTransfersWithIt()
    {
        using var bus = new Bus();
        bus.Controller.PlugIn(Stick(SimulatedUsbDevice.High));
        var client = bus.Driver.Client(StickKey);
        client.Receive(StickIn, 65_536);
        client.Receive(StickIn, 65_536);
        bus.Driver.Until(() => bus.Controller.BusyChannels == 1);
        bus.Controller.PullOut();
        bus.Driver.See("port 1: the device is gone");
        bus.Driver.Until(() => client.Usb.NextEnded(out _, out _, out _, out _) == Status.DeviceRemoved && bus.Controller.BusyChannels == 0);
        bus.Controller.PlugIn(Keyboard());
        bus.Driver.See("port 1: 0627:0001, full speed");
    }

    [Theory]
    [InlineData("reset")]
    [InlineData("address")]
    [InlineData("stalls")]
    public void ADeviceThatDoesNotWorkIsLeftAlone(string defect)
    {
        using var bus = new Bus();
        var bad = Stick(SimulatedUsbDevice.High);
        (bad.FailsReset, bad.FailsAddress, bad.Stalls) = (defect == "reset", defect == "address", defect == "stalls");
        bus.Controller.PlugIn(bad);
        bus.Driver.See("port 1: the device does not work: .*; leaving it alone");
        Assert.Equal(1, bus.Controller.Resets);
        bus.Controller.PullOut();
        bus.Controller.PlugIn(Keyboard());
        bus.Driver.See("port 1: 0627:0001, full speed");
    }

    [Fact]
    public void ThePortHasPowerAgainAfterAnOverload()
    {
        using var bus = new Bus();
        bus.Controller.PlugIn(Keyboard());
        bus.Driver.See("port 1: 0627:0001, full speed");
        bus.Controller.Overload();
        bus.Driver.See("port 1: a device takes too much power");
        bus.Driver.See("port 1: the device is gone");
        bus.Controller.EndOverload();
        bus.Driver.See("port 1: 0627:0001, full speed", 2);
    }

    /// <summary>As on a Raspberry Pi 3: everything is behind a fast hub, and most of it is slower.</summary>
    [Theory]
    [InlineData(SimulatedUsbDevice.Low)]
    [InlineData(SimulatedUsbDevice.Full)]
    [InlineData(SimulatedUsbDevice.High)]
    public void AKeyboardBehindAFastHubWorks(uint speed)
    {
        using var bus = new Bus();
        var (hub, keyboard) = (new SimulatedHub(bus.Controller, SimulatedUsbDevice.High), Keyboard(speed));
        bus.Controller.PlugIn(hub.Device);
        using var driver = new RunningHub(bus.Driver, hub, 1, true);
        hub.PlugIn(3, keyboard);
        var client = bus.Driver.Client(KeyboardKey);
        for (byte i = 0; i < 20; i++)
        {
            client.Receive(KeyboardIn, 8);
            if (i % 4 == 0)
                Thread.Sleep(20);
            bus.Controller.Act(() => keyboard.Endpoints[KeyboardIn].ToSend.Enqueue([i, 0, 0, 0, 0, 0, 0, 0]));
            Assert.Equal(i, client.Next().Data[0]);
        }

        Assert.Equal(speed != SimulatedUsbDevice.High, bus.Controller.Splits != 0);
        hub.PullOut(3);
        bus.Driver.See("port 1.3: the device is gone");
    }

    [Fact]
    public void ASlowStickBehindAFastHubWorks()
    {
        using var bus = new Bus();
        var (hub, stick) = (new SimulatedHub(bus.Controller, SimulatedUsbDevice.High), Stick(SimulatedUsbDevice.Full));
        bus.Controller.PlugIn(hub.Device);
        using var driver = new RunningHub(bus.Driver, hub, 1, true);
        hub.PlugIn(2, stick);
        var client = bus.Driver.Client(StickKey);
        var data = RandomNumberGenerator.GetBytes(5000);
        client.Send(StickOut, data);
        Assert.Equal(Status.Ok, client.Next().Result);
        Assert.Equal(data, stick.Endpoints[StickOut].Received.SelectMany(each => each));
        client.Receive(StickIn, 5000);
        Thread.Sleep(20);
        bus.Controller.Act(() =>
        {
            stick.Endpoints[StickIn].ToSend.Enqueue(data);
            bus.Controller.Errors[(stick, StickIn)] = 2;
        });
        Assert.Equal(data, client.Next().Data);
    }

    /// <summary>The driver may be too late for the second half, when the hub has thrown the result away. What was in it is lost, and the next one is out of step.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALateSecondHalfIsNotTheEnd(bool hasData)
    {
        using var bus = new Bus();
        var (hub, keyboard) = (new SimulatedHub(bus.Controller, SimulatedUsbDevice.High), Keyboard());
        bus.Controller.PlugIn(hub.Device);
        using var driver = new RunningHub(bus.Driver, hub, 1, true);
        hub.PlugIn(1, keyboard);
        var client = bus.Driver.Client(KeyboardKey);
        client.Receive(KeyboardIn, 8);
        bus.Controller.Act(() =>
        {
            for (byte i = 1; hasData && i <= 2; i++)
                keyboard.Endpoints[KeyboardIn].ToSend.Enqueue([i, 0, 0, 0, 0, 0, 0, 0]);
            bus.Controller.LoseTime = 9;
        });
        bus.Driver.Until(() => bus.Controller.LoseTime == 0);
        bus.Controller.Act(() => keyboard.Endpoints[KeyboardIn].ToSend.Enqueue([7, 0, 0, 0, 0, 0, 0, 0]));
        Assert.Equal(7, client.Next().Data[0]);
    }

    [Fact]
    public void NoControllerIsNoController()
    {
        var memory = new HostMemory(0x100_0000);
        var host = new NoHost(memory.Allocate);
        var dead = new SimulatedDwc2(memory);
        dead.Bytes.Clear();
        Assert.Equal(Status.NotFound, Dwc2Controller.Open(dead, host, _ => Status.Ok, 0, out _));
        // Without DMA; for devices only.
        Assert.Equal(Status.NotImplemented, Dwc2Controller.Open(new SimulatedDwc2(memory, 0x228D_DD40), host, _ => Status.Ok, 0, out _));
        Assert.Equal(Status.NotImplemented, Dwc2Controller.Open(new SimulatedDwc2(memory, 0x228D_DD54), host, _ => Status.Ok, 0, out _));
        // It does not reach the memory.
        Assert.Equal(Status.QuotaExceeded, Dwc2Controller.Open(new SimulatedDwc2(memory), new NoHost(new HostMemory(0x4000_0000).Allocate), _ => Status.Ok, SimulatedDwc2.BusOffset, out _));
    }

    [Fact]
    public void OneThatDoesNotComeOutOfAResetIsNotUsed()
    {
        using var bus = new Bus(Dwc2Fault.NeverReady);
        bus.Driver.See("the controller does not work and is not used any more");
        bus.Driver.Until(() => bus.Driver.HasEnded);
    }

    private sealed class Bus : IDisposable
    {
        public Bus(Dwc2Fault fault = Dwc2Fault.None)
        {
            var memory = new HostMemory(0x100_0000);
            Controller = new SimulatedDwc2(memory) { Fault = fault };
            Driver = new RunningDwc2(Controller, memory);
        }

        public SimulatedDwc2 Controller { get; }

        public RunningDwc2 Driver { get; }

        public void Dispose() => Driver.Dispose();
    }

    private sealed class RunningDwc2 : RunningController
    {
        private readonly Dwc2Controller _controller;

        public RunningDwc2(SimulatedDwc2 device, HostMemory memory)
            : base(device, memory)
        {
            Assert.Equal(Status.Ok, Dwc2Controller.Open(device, this, device.Wait, SimulatedDwc2.BusOffset, out var controller));
            _controller = controller!;
            Begin(_controller.Run);
        }

        protected override void Cancel() => _controller.Cancel();

        protected override void Stop() => _controller.Stop(surprise: false);
    }
}
