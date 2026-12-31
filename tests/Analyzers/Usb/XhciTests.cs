using System.Diagnostics;
using DotOS.Abi;
using DotOS.Drivers;
using DotOS.Drivers.Block;
using DotOS.Drivers.Usb.Host;
using DotOS.Drivers.Usb.Xhci;
using DotOS.Sdk.Testing;
using Xunit;

namespace DotOS.Tests.Analyzers.Usb;

/// <summary>The xHCI driver (#81) against a simulated controller.</summary>
public sealed class XhciTests
{
    private const uint EnableSlot = 9;
    private const uint AddressDevice = 11;
    private const uint EvaluateContext = 13;

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void DevicesOfEverySpeedAreRecognised(bool largeContexts, bool has64Bits)
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory, largeContexts, has64Bits);
        device.PlugIn(1, Keyboard());
        device.PlugIn(2, new SimulatedUsbDevice(0x1111, 0x0001, SimulatedUsbDevice.Low, 8));
        device.PlugIn(3, new SimulatedUsbDevice(0x2222, 0x00ab, SimulatedUsbDevice.High, 64));
        device.PlugIn(6, Stick());
        using var driver = new RunningXhci(device, memory);
        driver.See("8 ports");
        driver.See("port 1: 0627:0001, full speed");
        driver.See("port 2: 1111:0001, low speed");
        driver.See("port 3: 2222:00ab, high speed");
        driver.See("port 6: 46f4:0001, super speed");
        Assert.Equal(4, device.EnabledSlots);
        Assert.All(driver.AskedForLow, isLow => Assert.Equal(!has64Bits, isLow));
    }

    [Fact]
    public void ADeviceCanComeAndGoManyTimes()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        using var driver = new RunningXhci(device, memory);
        driver.See("8 ports");
        for (var i = 1; i <= 12; i++)
        {
            var port = i % 2 == 0 ? 2 : 7;
            device.PlugIn(port, port == 2 ? Keyboard() : Stick());
            driver.See(port == 2 ? "port 2: 0627:0001, full speed" : "port 7: 46f4:0001, super speed", (i + 1) / 2);
            device.PullOut(port);
            driver.See($"port {port}: the device is gone", (i + 1) / 2);
            driver.Until(() => device.EnabledSlots == 0);
        }

        Assert.Equal(1, device.Starts);
    }

    /// <summary>Out and in again before anybody looked: it is not the same device.</summary>
    [Fact]
    public void AQuickSwapIsNoticed()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        device.PlugIn(1, Keyboard());
        using var driver = new RunningXhci(device, memory);
        driver.See("port 1: 0627:0001, full speed");
        device.Act(() =>
        {
            device.PullOut(1);
            device.PlugIn(1, new SimulatedUsbDevice(0x1111, 0x0002, SimulatedUsbDevice.High, 64));
        });
        driver.See("port 1: the device is gone");
        driver.See("port 1: 1111:0002, high speed");
        Assert.Equal(1, device.EnabledSlots);
    }

    [Theory]
    [InlineData(EnableSlot)]
    [InlineData(AddressDevice)]
    [InlineData(EvaluateContext)]
    public void ADeviceThatIsPulledOutMeanwhileLeavesNothingBehind(uint command)
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory) { PullOutAt = (command, 1) };
        device.PlugIn(1, new SimulatedUsbDevice(0x1111, 1, SimulatedUsbDevice.Full, 64));
        using var driver = new RunningXhci(device, memory);
        driver.Until(() => device.PullOutAt is null && device.EnabledSlots == 0);
        device.PlugIn(1, Keyboard());
        driver.See("port 1: 0627:0001, full speed");
        Assert.DoesNotContain(driver.Lines, line => line.Contains("does not work"));
        Assert.Equal(1, device.EnabledSlots);
        Assert.Equal(1, device.Starts);
    }

    public static TheoryData<string> Defects => ["reset", "address", "silent", "stalls", "short", "nonsense", "packet"];

    /// <summary>It is tried three times; the ports beside it work, and so does what is plugged in after it.</summary>
    [Theory]
    [MemberData(nameof(Defects))]
    public void ADeviceThatDoesNotWorkIsLeftAlone(string defect)
    {
        var bad = Keyboard();
        switch (defect)
        {
            case "reset":
                bad.FailsReset = true;
                break;
            case "address":
                bad.FailsAddress = true;
                break;
            case "silent":
                bad.IsSilent = true;
                break;
            case "stalls":
                bad.Stalls = true;
                break;
            case "short":
                bad.Descriptor = bad.Descriptor[..12];
                break;
            case "nonsense":
                bad.Descriptor[1] = 9;
                break;
            default:
                bad.Descriptor[7] = 13;
                break;
        }

        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        device.PlugIn(1, bad);
        device.PlugIn(6, Stick());
        using var driver = new RunningXhci(device, memory);
        driver.See("port 1: the device does not work: .*; trying again", 2);
        driver.See("port 1: the device does not work: .*; leaving it alone");
        driver.See("port 6: 46f4:0001, super speed");
        Assert.Equal(1, device.EnabledSlots);
        device.PullOut(1);
        device.PlugIn(1, Keyboard());
        driver.See("port 1: 0627:0001, full speed");
        Assert.Equal(1, device.Starts);
    }

    /// <summary>The change of the one that went and of the one that came are acknowledged as one.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    public void ADeviceThatComesWhileTheLastIsAcknowledgedIsFound(int port)
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        device.PlugIn(port, port == 1 ? Keyboard() : Stick());
        using var driver = new RunningXhci(device, memory);
        driver.See($"port {port}: .* speed");
        device.PlugInBeforeAcknowledged = (port, port == 1 ? Keyboard() : Stick());
        device.PullOut(port);
        driver.See($"port {port}: the device is gone");
        driver.See($"port {port}: .* speed", 2);
    }

    /// <summary>It takes the controller down each time, which looks new to it after every reset.</summary>
    [Fact]
    public void ADeviceThatHangsTheControllerIsLeftAloneToo()
    {
        var bad = Keyboard();
        bad.HangsAddress = true;
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        device.PlugIn(1, bad);
        device.PlugIn(6, Stick());
        using var driver = new RunningXhci(device, memory);
        driver.See("port 1: the device does not work: .*; leaving it alone");
        driver.See("port 6: 46f4:0001, super speed");
        Assert.Equal(4, device.Starts);
        device.PullOut(1);
        device.PlugIn(1, Keyboard());
        driver.See("port 1: 0627:0001, full speed");
        Assert.Equal(4, device.Starts);
    }

    [Fact]
    public void ALinkThatDidNotComeUpIsResetWarm()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        device.PlugInStuck(5, Stick());
        var bad = Stick();
        bad.FailsReset = true;
        device.PlugInStuck(6, bad);
        using var driver = new RunningXhci(device, memory);
        driver.See("port 5: 46f4:0001, super speed");
        driver.See("port 6: the device does not work: .*; leaving it alone");
    }

    [Fact]
    public void APortThatTurnsOffIsBroughtBack()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        device.PlugIn(1, Keyboard());
        using var driver = new RunningXhci(device, memory);
        driver.See("port 1: 0627:0001, full speed");
        device.TurnOff(1);
        driver.See("port 1: the device is gone");
        driver.See("port 1: 0627:0001, full speed", 2);
        Assert.Equal(1, device.EnabledSlots);
    }

    [Fact]
    public void PortsAreGivenPower()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        device.CutPower();
        using var driver = new RunningXhci(device, memory);
        driver.See("8 ports");
        Assert.True(device.HasPower);
    }

    /// <summary>Without its event, and without an interrupt.</summary>
    [Theory]
    [InlineData(XhciFault.NoPortEvents, true)]
    [InlineData(XhciFault.None, false)]
    public void ALostEventOnlyCostsTime(XhciFault fault, bool hasInterrupt)
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory) { Fault = fault };
        using var driver = new RunningXhci(device, memory, device.Interrupt.Wait, isPolled: !hasInterrupt);
        driver.See("8 ports");
        device.PlugIn(2, Keyboard());
        driver.See("port 2: 0627:0001, full speed");
    }

    [Theory]
    [InlineData(FirmwareManners.LetsGo, false)]
    [InlineData(FirmwareManners.LetsGoLate, false)]
    [InlineData(FirmwareManners.NeverLetsGo, true)]
    public void TheFirmwareIsAskedToLetGo(FirmwareManners firmware, bool isTaken)
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory, firmware: firmware);
        Assert.True(device.IsFirmwares);
        using var driver = new RunningXhci(device, memory);
        driver.See("8 ports");
        Assert.False(device.IsFirmwares);
        Assert.Equal(0u, device.FirmwareInterrupts);
        Assert.Equal(isTaken, driver.Lines.Any(line => line.StartsWith("the firmware does not let go", StringComparison.Ordinal)));
    }

    /// <summary>Those that mean nothing are passed over, over many turns of the ring.</summary>
    [Fact]
    public void EventsThatMeanNothingDoNoHarm()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        device.PlugIn(1, Keyboard());
        using var driver = new RunningXhci(device, memory);
        driver.See("port 1: 0627:0001, full speed");
        for (var i = 0; i < 1500; i++)
        {
            device.Send(0xEF00_0000, 1u << 24, 34 << 10);               // a port that does not exist
            device.Send(ulong.MaxValue, 1u << 24, 32u << 10 | 0xFFu << 24 | 31 << 16);
            device.Send(0, 0, 63 << 10);
            if (i % 20 == 0)
                Thread.Sleep(2);
        }

        device.PlugIn(6, Stick());
        driver.See("port 6: 46f4:0001, super speed");
        Assert.Equal(1, device.Starts);
    }

    [Theory]
    [InlineData(XhciFault.CommandsHang)]
    [InlineData(XhciFault.WrongCommand)]
    [InlineData(XhciFault.WrongSlot)]
    public void AControllerThatFailsACommandIsResetAndGoesOn(XhciFault fault)
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory) { Fault = fault };
        using var driver = new RunningXhci(device, memory);
        driver.See("8 ports");
        device.PlugIn(6, Stick());
        driver.See("the controller failed; resetting it");
        device.Fault = XhciFault.None;
        driver.See("port 6: 46f4:0001, super speed");
        Assert.True(device.Starts >= 2);
        Assert.Equal(device.Starts, driver.Resets);
    }

    /// <summary>A command nobody gave ends, or it reports an error: with what is plugged in, it starts anew.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AControllerThatStopsIsReset(bool isError)
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        device.PlugIn(6, Stick());
        using var driver = new RunningXhci(device, memory);
        driver.See("port 6: 46f4:0001, super speed");
        if (isError)
            device.Fail();
        else
            device.Send(0x1000, 1u << 24, 33 << 10);
        driver.See("the controller failed; resetting it");
        driver.See("port 6: 46f4:0001, super speed", 2);
        Assert.Equal(1, device.EnabledSlots);
    }

    [Fact]
    public void AControllerThatNeverStartsIsNotUsed()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory) { Fault = XhciFault.NeverReady };
        using var driver = new RunningXhci(device, memory);
        driver.See("the controller did not start; resetting it");
        Assert.Equal(0, driver.Resets);
        Assert.Equal(0, device.Starts);
    }

    /// <summary>Its registers read as all ones: nothing goes on for ever.</summary>
    [Fact]
    public void AControllerThatIsGoneIsGivenUp()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        device.PlugIn(1, Keyboard());
        using var driver = new RunningXhci(device, memory);
        driver.See("port 1: 0627:0001, full speed");
        device.Gone = true;
        driver.See("the controller does not work and is not used any more");
        driver.Until(() => driver.HasEnded);
        Assert.Equal(Status.InvalidArgument, XhciController.Open(device, new NoHost(memory.Allocate), new CompletionWait(null), out _));
    }

    [Fact]
    public void StoppingItHaltsIt()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        var driver = new RunningXhci(device, memory);
        driver.See("8 ports");
        Assert.True(device.IsRunning);
        driver.Dispose();
        Assert.False(device.IsRunning);
    }

    [Fact]
    public void WithoutMemoryItIsNotOpened()
    {
        var memory = new HostMemory();
        var device = new SimulatedXhci(memory);
        for (var allowed = 0; allowed < 5 + SimulatedXhci.Scratchpads; allowed++)
        {
            var left = allowed;
            // Never several pages at once, so that each is counted.
            Assert.Equal(Status.QuotaExceeded, XhciController.Open(device, new NoHost(bytes => bytes == DmaPages.PageBytes && left-- > 0 ? memory.Allocate(bytes) : null), new CompletionWait(null), out _));
        }
    }

    /// <summary>Whatever its registers say, it is refused or opened: no access goes outside them.</summary>
    [Fact]
    public void NoRegistersLeadOutsideThem()
    {
        var random = new Random(81);
        var memory = new HostMemory();
        for (var i = 0; i < 2000; i++)
        {
            var device = new SimulatedXhci(memory);
            for (var changes = random.Next(1, 4); changes > 0; changes--)
            {
                int[] places = [0x00, 0x04, 0x10, 0x14, 0x18, 0x3000, 0x3010, 0x3030, 0x3038, 0x3050, 0x3058];
                BitConverter.TryWriteBytes(device.Bytes[places[random.Next(places.Length)]..], random.Next());
            }

            XhciController.Open(device, new NoHost(_ => null), new CompletionWait(null), out _);
        }
    }

    /// <summary>Whatever is added together stays together, and what follows is never the controller's, however often it went around.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(ProducerRing.MostTogether)]
    public void ARingLeadsBackToItsStart(int most)
    {
        var entries = new HostMemory().Allocate(ProducerRing.Bytes);
        var ring = new ProducerRing(entries);
        var random = new Random(82);
        var (at, cycle) = (0, 1u);
        for (var i = 1u; i < 5000; i++)
        {
            var count = random.Next(1, most + 1);
            var address = ring.Begin(count);
            if (Type(at) == (uint)TrbType.Link && Cycle(at) == cycle)
            {
                Assert.True(at + count * Trb.Bytes > ProducerRing.Bytes - Trb.Bytes);
                Assert.Equal(2u, entries.Read32(at + 12) & 2);
                Assert.Equal((uint)entries.PhysicalAddress, entries.Read32(at));
                (at, cycle) = (0, cycle ^ 1);
            }

            Assert.Equal(entries.PhysicalAddress + (ulong)at, address);
            for (var n = 0; n < count; n++)
            {
                ring.Put(i, i, Trb.ControlOf(TrbType.EnableSlot));
                Assert.NotEqual(cycle, Cycle(at));
            }

            ring.End();
            for (var n = 0; n < count; n++, at += Trb.Bytes)
            {
                Assert.Equal(i, entries.Read32(at));
                Assert.Equal(cycle, Cycle(at));
            }

            Assert.NotEqual(cycle, Cycle(at));
        }

        uint Type(int place) => entries.Read32(place + 12) >> 10 & 0x3F;
        uint Cycle(int place) => entries.Read32(place + 12) & 1;
    }

    private static SimulatedUsbDevice Keyboard() => UsbSamples.Keyboard();

    private static SimulatedUsbDevice Stick() => UsbSamples.Stick();
}
