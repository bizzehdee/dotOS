using DotKernel.Abi;
using DotKernel.Drivers.Block;
using DotKernel.Drivers.Block.Ahci;
using DotKernel.Sdk.Testing;
using Xunit;

namespace DotKernel.Tests.Analyzers.Block;

/// <summary>The AHCI driver (#70) against a simulated controller.</summary>
[Collection(BlockCollection.Name)]
public sealed class AhciTests
{
    [Fact]
    public void EachDiskIsServedAndEmptyPortsAreNot()
    {
        var small = new SimulatedAtaDisk(1024);
        var large = new SimulatedAtaDisk(256, 4096);
        using var machine = new Machine(small, null, large);
        Assert.Equal([(512, 1024UL, 128u), (4096, 256UL, 16u)], machine.Disks.Select(d => (d.BlockBytes, d.Blocks, d.MaxBlocks)));
        machine.Disks[0].CheckBasics();
        Assert.All(large.Data, b => Assert.Equal(0, b));
        machine.Disks[1].CheckBasics();
        Assert.Equal(large.Data, large.Durable);
        Assert.Equal(Status.Ok, machine.Disks[0].Write(0, Filled(1)));
        Assert.NotEqual(small.Data, small.Durable);
    }

    [Fact]
    public void ItWorksWithoutInterrupts()
    {
        using var machine = new Machine(false, false, new SimulatedAtaDisk(256));
        machine.Disks[0].CheckBasics();
        Assert.False(machine.Device.IsListening);
    }

    [Fact]
    public void WhatIsNoUsableDiskIsLeftAlone()
    {
        using var machine = new Machine(new SimulatedAtaDisk(64) { Signature = 0xEB14_0101 }, new SimulatedAtaDisk(64) { HasLongAddresses = false },
            new SimulatedAtaDisk(32));
        Assert.Equal(32UL, Assert.Single(machine.Disks).Blocks);
    }

    [Fact]
    public void AControllerWithout64BitAddressesGetsLowMemory()
    {
        var memory = new HostMemory();
        var device = new SimulatedAhci(memory, new SimulatedAtaDisk(64)) { Capabilities = 0 };
        var low = new List<bool>();
        Assert.Equal(Status.Ok, AhciController.Open(device, (bytes, isLow) =>
        {
            low.Add(isLow);
            return memory.Allocate(bytes);
        }, _ => new CompletionWait(null), _ => { }, false, out var controller));
        Assert.Equal(Status.Ok, controller!.FindDisks([]));
        Assert.Equal([true, true], low);
    }

    [Fact]
    public void TheFirmwareIsAskedForTheController()
    {
        var memory = new HostMemory();
        var device = new SimulatedAhci(memory, new SimulatedAtaDisk(64)) { FirmwareOwns = true };
        Assert.Equal(Status.Ok, AhciController.Open(device, (bytes, _) => memory.Allocate(bytes), _ => new CompletionWait(null), _ => { }, false, out var controller));
        Assert.Equal(Status.Ok, controller!.FindDisks([]));
        Assert.False(device.FirmwareOwns);
    }

    /// <summary>The port stops at an error; the driver starts it again without a reset.</summary>
    [Fact]
    public void ABadBlockIsAnErrorAndTheRestGoesOn()
    {
        var disk = new SimulatedAtaDisk(64) { BadBlock = 9 };
        using var machine = new Machine(disk);
        var resets = machine.Device.LinkResets;
        Assert.Equal(Status.DeviceError, machine.Disks[0].Read(8, 4, out _));
        Assert.Equal(Status.DeviceError, machine.Disks[0].Write(9, Filled(1)));
        Assert.Equal(Status.Ok, machine.Disks[0].Write(10, Filled(2)));
        Assert.Equal(Status.Ok, machine.Disks[0].Read(10, 1, out var back));
        Assert.Equal(Filled(2), back);
        Assert.Equal(resets, machine.Device.LinkResets);
    }

    [Fact]
    public void AReadThatMovedTooLittleIsAnError()
    {
        var disk = new SimulatedAtaDisk(64);
        using var machine = new Machine(disk);
        disk.Fault = AhciFault.ShortRead;
        Assert.Equal(Status.DeviceError, machine.Disks[0].Read(0, 4, out _));
        disk.Fault = AhciFault.None;
        Assert.Equal(Status.Ok, machine.Disks[0].Read(0, 4, out _));
    }

    /// <summary>The disk loses its link and comes back, as the same one.</summary>
    [Fact]
    public void ADiskThatDoesNotAnswerIsReset()
    {
        var disk = new SimulatedAtaDisk(64);
        using var machine = new Machine(true, true, disk);
        Assert.Equal(Status.Ok, machine.Disks[0].Write(1, Filled(3)));
        var resets = machine.Device.LinkResets;
        machine.Device.LinkIsReset = () => disk.Fault = AhciFault.None;
        disk.Fault = AhciFault.Hangs;
        Assert.Equal(Status.TimedOut, machine.Disks[0].Read(1, 1, out _));
        Assert.Equal(resets + 1, machine.Device.LinkResets);
        Assert.Equal(Status.Ok, machine.Disks[0].Read(1, 1, out var back));
        Assert.Equal(Filled(3), back);
    }

    /// <summary>A client's blocks are never read from, or written to, a disk that took the other's place.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnotherDiskOnThePortIsNotTakenForTheFirst(bool duringAReset)
    {
        var first = new SimulatedAtaDisk(64);
        var second = new SimulatedAtaDisk(64, serial: "DK-2");
        using var machine = new Machine(true, true, first);
        if (duringAReset)
        {
            machine.Device.LinkIsReset = () => machine.Device.Replace(0, second);
            first.Fault = AhciFault.Hangs;
            Assert.Equal(Status.TimedOut, machine.Disks[0].Write(0, Filled(1)));
        }
        else
        {
            machine.Device.Replace(0, second);
        }

        Assert.NotEqual(Status.Ok, machine.Disks[0].Write(0, Filled(1)));
        Assert.NotEqual(Status.Ok, machine.Disks[0].Read(0, 1, out _));
        Assert.All(second.Data, b => Assert.Equal(0, b));
    }

    /// <summary>The other port goes on while one waits for its disk.</summary>
    [Fact]
    public async Task ADiskThatHangsDoesNotHoldTheOthers()
    {
        var slow = new SimulatedAtaDisk(64);
        using var machine = new Machine(slow, new SimulatedAtaDisk(512));
        slow.Fault = AhciFault.Hangs;
        var cancellation = TestContext.Current.CancellationToken;
        var before = machine.Device.Commands;
        var request = Task.Run(() => machine.Disks[0].Read(0, 1, out _), cancellation);
        while (machine.Device.Commands == before)
            await Task.Delay(1, cancellation);
        machine.Disks[1].CheckBasics();
        Assert.False(request.IsCompleted);
        machine.Disks[0].Requests.Stop();
        Assert.Equal(Status.DeviceRemoved, await request.WaitAsync(TimeSpan.FromSeconds(10), cancellation));
    }

    [Fact]
    public void StoppingStopsEveryPort()
    {
        using var machine = new Machine(new SimulatedAtaDisk(64), null, new SimulatedAtaDisk(64));
        Assert.True(machine.Device.IsRunning(0));
        machine.Controller.Cancel();
        machine.Controller.Stop(false);
        Assert.False(machine.Device.IsRunning(0) || machine.Device.IsRunning(1) || machine.Device.IsRunning(2) || machine.Device.IsListening);
    }

    /// <summary>A port that keeps the memory it was given: only a reset of the controller takes it back.</summary>
    [Fact]
    public void APortThatDoesNotStopHasTheControllerReset()
    {
        var disk = new SimulatedAtaDisk(64);
        using var machine = new Machine(disk);
        disk.Fault = AhciFault.NeverStops;
        machine.Controller.Cancel();
        machine.Controller.Stop(false);
        Assert.False(machine.Device.IsRunning(0));
    }

    private static byte[] Filled(byte value) => [.. Enumerable.Repeat(value, 512)];

    /// <summary>A controller with its driver, and a thread that takes its interrupt as the driver's does.</summary>
    private sealed class Machine : IDisposable
    {
        private readonly Thread? _listener;
        private readonly HostIrq[] _alerts;

        public Machine(params SimulatedAtaDisk?[] disks) : this(true, false, disks)
        {
        }

        public Machine(bool interrupts, bool impatient, params SimulatedAtaDisk?[] disks)
        {
            var memory = new HostMemory();
            Device = new SimulatedAhci(memory, disks);
            _alerts = [.. disks.Select(_ => new HostIrq())];
            // An impatient wait takes no time; the simulated controller has finished by then, or never will.
            Assert.Equal(Status.Ok, AhciController.Open(Device, (bytes, _) => memory.Allocate(bytes),
                port => impatient ? BlockClient.Impatient() : new CompletionWait(interrupts ? _alerts[port].Wait : null),
                port => _alerts[port].Raise(), interrupts, out var controller));
            Controller = controller!;
            if (interrupts)
            {
                _listener = new Thread(() =>
                {
                    while (Device.Interrupt.Wait() == Status.Ok)
                        Controller.OnInterrupt();
                });
                _listener.Start();
            }

            var found = new List<IDisk>();
            Assert.Equal(Status.Ok, Controller.FindDisks(found));
            Disks = [.. found.Select(disk => new BlockClient(disk))];
        }

        public SimulatedAhci Device { get; }

        public AhciController Controller { get; }

        public BlockClient[] Disks { get; }

        public void Dispose()
        {
            Device.Interrupt.Remove();
            _listener?.Join();
        }
    }
}
