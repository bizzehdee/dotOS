using DotOS.Abi;
using DotOS.Drivers.Usb;
using DotOS.Drivers.Usb.Hid;
using DotOS.Interfaces;
using DotOS.Sdk.Testing;
using DotOS.Tests.Analyzers.Block;
using Xunit;
using static DotOS.Tests.Analyzers.Usb.HidSamples;

namespace DotOS.Tests.Analyzers.Usb;

/// <summary>The <c>usb-hid</c> driver (#83) with simulated keyboards and mice, on the real <c>xhci</c> driver and a simulated controller.</summary>
[Collection(BlockCollection.Name)]
public sealed class HidDriverTests
{
    private const ulong SetReportProtocol = 0x0001_0B21;
    private const ulong SetBootProtocol = 0x0000_0B21;
    private const ulong SetIdle = 0x0000_0A21;

    private static SimulatedUsbDevice Device(uint speed = SimulatedUsbDevice.Full) => new(0x1234, 0x5678, speed, speed == SimulatedUsbDevice.High ? 64 : 8);

    [Fact]
    public void KeysReachInputAndAreLetGoWhenItIsPulledOut()
    {
        using var bus = new Bus();
        var keyboard = Device().Hid(1, 1, Keyboard);
        bus.Controller.PlugIn(1, keyboard);
        using var driver = bus.Drive("usb-class:03:01:01");
        driver.See("keyboard");
        Assert.Contains(SetReportProtocol, keyboard.Requests);
        Assert.Contains(SetIdle, keyboard.Requests);
        bus.Send(keyboard, 0x81, "02 00 04 00 00 00 00 00");
        driver.Gets("+LeftShift", "+A");
        bus.Controller.PullOut(1);
        driver.Gets("-A", "-LeftShift");
        bus.Xhci.Until(() => driver.HasEnded);
    }

    [Theory]
    [InlineData(SimulatedUsbDevice.Low)]
    [InlineData(SimulatedUsbDevice.High)]
    public void ADeviceCanBeBoth(uint speed)
    {
        using var bus = new Bus();
        // The mouse's reports take several packets at low speed.
        var receiver = Device(speed).Hid(1, 1, Keyboard).Hid(0, 0, GamingMouse);
        bus.Controller.PlugIn(1, receiver);
        using var keys = bus.Drive("usb-class:03:01:01");
        using var mouse = bus.Drive("usb-class:03:00:00");
        keys.See("keyboard");
        mouse.See("keyboard and mouse");
        for (var i = 0; i < 50; i++)
        {
            bus.Send(receiver, 0x81, "00 00 04 00 00 00 00 00");
            bus.Send(receiver, 0x82, "01 01 05 00 FB FF 01 00 ");
            keys.Gets("+A");
            mouse.Gets("move 5 -5", "wheel 0 -1", "+button 0");
            bus.Send(receiver, 0x81, "00 00 00 00 00 00 00 00");
            bus.Send(receiver, 0x82, "01 00 00 00 00 00 00 00");
            keys.Gets("-A");
            mouse.Gets("-button 0");
        }

        // One without the boot subclass is not asked for a protocol.
        Assert.DoesNotContain(receiver.Requests, each => (each & 0xFFFF) == 0x0B21 && (byte)(each >> 32) == 1);
    }

    public static TheoryData<string> Defects => ["refused", "short", "broken", "useless"];

    /// <summary>What it says cannot be used, but every boot device can do the same few things.</summary>
    [Theory]
    [MemberData(nameof(Defects))]
    public void WithoutAReportDescriptorTheBootProtocolIsUsed(string defect)
    {
        using var bus = new Bus();
        var mouse = Device().Hid(1, 2, defect switch { "broken" => [0xC0], "useless" => Gamepad, _ => Mouse });
        var answer = mouse.OnRequest!;
        mouse.OnRequest = (setup, data) => (setup & 0xFFFF) != 0x0681 || defect is "broken" or "useless" ? answer(setup, data) : defect == "refused" ? null : [5, 1, 9];
        bus.Controller.PlugIn(1, mouse);
        using var driver = bus.Drive("usb-class:03:01:02");
        driver.See("mouse, boot protocol");
        Assert.Contains(SetBootProtocol, mouse.Requests);
        bus.Send(mouse, 0x81, "01 02 03");
        driver.Gets("move 2 3", "+button 0");
    }

    [Theory]
    [InlineData("", "what it reports cannot be read")]
    [InlineData("C0", "what it reports cannot be read")]
    [InlineData("05 01 09 05 A1 01 09 30 15 00 25 7F 75 08 95 01 81 02 C0", "it has neither keys nor a pointer")]
    public void OneThatIsNoneIsLeftAlone(string descriptor, string says)
    {
        using var bus = new Bus();
        bus.Controller.PlugIn(1, Device().Hid(0, 0, Bytes(descriptor)));
        using var driver = bus.Drive("usb-class:03:00:00");
        driver.See(says);
        bus.Xhci.Until(() => driver.HasEnded);
    }

    /// <summary>What was held is let go, as its release may have been lost, and it goes on.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void AfterAnErrorItGoesOn(bool isHalted, bool refusesClear)
    {
        using var bus = new Bus();
        var keyboard = Device().Hid(1, 1, Keyboard);
        keyboard.RefusesClear = refusesClear;
        bus.Controller.PlugIn(1, keyboard);
        using var driver = bus.Drive("usb-class:03:01:01");
        driver.See("keyboard");
        for (var i = 0; i < 8; i++)
        {
            bus.Send(keyboard, 0x81, "00 00 04 00 00 00 00 00");
            driver.Gets("+A");
            bus.Do(() => _ = isHalted ? keyboard.Endpoints[0x81].IsHalted = true : keyboard.Endpoints[0x81].FailsOnce = true);
            bus.Send(keyboard, 0x81, "00 00 04 05 00 00 00 00");
            driver.Gets("-A", "+A", "+B");
            bus.Send(keyboard, 0x81, "00 00 00 00 00 00 00 00");
            driver.Gets("-A", "-B");
        }

        Assert.Equal(["keyboard"], driver.Lines);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADriverThatIsStoppedLetsGoAndTheNextGoesOn(bool refusesClear)
    {
        using var bus = new Bus();
        var keyboard = Device().Hid(1, 1, Keyboard);
        keyboard.RefusesClear = refusesClear;
        bus.Controller.PlugIn(1, keyboard);
        for (var i = 0; i < 5; i++)
        {
            using var driver = bus.Drive("usb-class:03:01:01");
            driver.See("keyboard");
            bus.Send(keyboard, 0x81, "00 00 04 00 00 00 00 00");
            driver.Gets("+A");
            driver.Dispose();
            driver.Gets("-A");
            // One report more or less, so that both sides have to go on counting where they were.
            for (var more = 0; more < i; more++)
                bus.Send(keyboard, 0x81, "00 00 00 00 00 00 00 00");
        }

        // Nothing had halted.
        Assert.DoesNotContain(keyboard.Requests, each => (each & 0xFFFF) == 0x0102);
    }

    [Fact]
    public void AKeyboardGoesOnAfterTheMachineSleptAndHoldsNothingDown()
    {
        using var bus = new Bus();
        var keyboard = Device().Hid(1, 1, Keyboard);
        bus.Controller.PlugIn(1, keyboard);
        using var driver = bus.Drive("usb-class:03:01:01");
        driver.See("keyboard");
        for (var i = 1; i <= 3; i++)
        {
            bus.Send(keyboard, 0x81, "00 00 04 00 00 00 00 00");
            driver.Gets("+A");
            driver.Sleep();
            driver.Gets("-A");
            bus.Xhci.Until(() => keyboard.Requests.Count(each => each == SetIdle) == i + 1);
            Assert.Equal(i + 1, keyboard.Requests.Count(each => each == SetReportProtocol));
        }

        Assert.Empty(bus.Xhci.Removed);
        Assert.False(driver.HasEnded);
    }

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

        public RunningHid Drive(string key) => new(Xhci, key);

        public void Send(SimulatedUsbDevice device, byte endpoint, string report) => Do(() => device.Endpoints[endpoint].ToSend.Enqueue(Bytes(report)));

        public void Do(Action what)
        {
            Controller.Act(what);
            Controller.Stir();
        }

        public void Dispose() => Xhci.Dispose();
    }

    /// <summary>The driver at work for one interface, on a thread of its own.</summary>
    private sealed class RunningHid : IDisposable
    {
        private readonly RunningXhci _bus;
        private readonly UsbLink _link;
        private readonly Thread _worker;
        private readonly NotedInput _input = new();
        private readonly List<string> _lines = [];
        private readonly List<string> _events = [];
        private Exception? _failure;
        private bool _isStopped;

        public RunningHid(RunningXhci bus, string key)
        {
            _bus = bus;
            Assert.Equal(Status.Ok, UsbLink.Open(new CopyingBus(new UsbInterfaceProxy(bus.Find(key).Endpoint)), () => (ulong)Environment.TickCount64, out var link));
            _link = link!;
            var driver = new HidDevice(_link, _input, line =>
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

        public void See(string line) => _bus.Until(() => Lines.Contains(line), $"'{line}' among [{string.Join("; ", Lines)}]");

        /// <summary>These, in this order, and nothing else.</summary>
        public void Gets(params string[] events)
        {
            _bus.Until(() =>
            {
                _events.AddRange(_input.Take());
                return _events.Count >= events.Length;
            }, string.Join(", ", events));
            Assert.Equal(events, _events);
            _events.Clear();
        }

        public void Dispose()
        {
            if (_isStopped)
                return;
            _isStopped = true;
            _link.Cancel();
            _worker.Join();
            _link.Close();
            Assert.Null(_failure);
        }
    }
}
