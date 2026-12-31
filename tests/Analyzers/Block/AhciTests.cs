using DotOS.Abi;
using DotOS.Drivers.Block;
using DotOS.Drivers.Block.Ahci;
using DotOS.Sdk.Testing;
using Xunit;

namespace DotOS.Tests.Analyzers.Block;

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

    /// <summary>#169: not before the firmware has let go of it, which may be using memory of its own; and again once it is reset.</summary>
    [Fact]
    public void AControllerReachesNoMemoryUntilItIsReset()
    {
        var memory = new HostMemory();
        var device = new SimulatedAhci(memory, new SimulatedAtaDisk(64)) { FirmwareOwns = true };
        var calls = new List<(bool MayUse, bool FirmwareOwns, int LinkResets)>();
        Assert.Equal(Status.Ok, AhciController.Open(device, (bytes, _) => memory.Allocate(bytes), _ => new CompletionWait(null), _ => { }, false, out var controller,
            mayUse => calls.Add((mayUse, device.FirmwareOwns, device.LinkResets))));
        Assert.Equal(Status.Ok, controller!.FindDisks([]));
        Assert.Equal([(false, false, 0), (true, false, 0)], calls);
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

    /// <summary>The link goes down and up in a reset too, and a disk can take long after it: it is not to be taken for another.</summary>
    [Fact]
    public async Task ADiskThatIsSlowAfterAResetIsStillTheSame()
    {
        var disk = new SimulatedAtaDisk(64);
        using var machine = new Machine(true, true, disk);
        var cancellation = TestContext.Current.CancellationToken;
        List<IDisk> gone = [], found = [];
        var watcher = Task.Run(() => machine.Controller.WaitForChanges(gone, found), cancellation);
        var isReset = false;
        machine.Device.LinkIsReset = () =>
        {
            disk.Fault = AhciFault.NeverReady;
            isReset = true;
        };
        disk.Fault = AhciFault.Hangs;
        var request = Task.Run(() => machine.Disks[0].Read(1, 1, out _), cancellation);
        while (!Volatile.Read(ref isReset))
            await Task.Delay(1, cancellation);
        await Task.Delay(200, cancellation);
        machine.Device.BecomeReady(0);
        Assert.Equal(Status.TimedOut, await request.WaitAsync(TimeSpan.FromSeconds(10), cancellation));
        Assert.Equal(Status.Ok, machine.Disks[0].Read(1, 1, out _));
        Assert.False(watcher.IsCompleted);
        machine.Controller.Cancel();
        Assert.Equal(Status.DeviceRemoved, await watcher.WaitAsync(TimeSpan.FromSeconds(10), cancellation));
        Assert.Empty(gone.Concat(found));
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

        // And it is found as a disk of its own.
        var (gone, found) = machine.NextChange();
        Assert.Equal([machine.Found[0]], gone);
        Assert.Empty(found);
        machine.Disks[0].Requests.Stop();
        (gone, found) = machine.NextChange();
        Assert.Empty(gone);
        Assert.Equal(Status.Ok, new BlockClient(Assert.Single(found)).Write(0, Filled(9)));
        Assert.Equal(Filled(9), second.Data[..512]);
        Assert.Equal(Status.DeviceRemoved, machine.Found[0].Write(1, 1));
        Assert.Equal(Status.DeviceRemoved, machine.Found[0].Flush());
        Assert.All(second.Data[512..], b => Assert.Equal(0, b));
        Assert.All(first.Data, b => Assert.Equal(0, b));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADiskIsFoundWhenItIsPluggedInAndGoesWhenItIsPulledOut(bool interrupts)
    {
        var other = new SimulatedAtaDisk(512);
        using var machine = new Machine(interrupts, false, null, other);
        for (var round = 0; round < 3; round++)
        {
            var disk = new SimulatedAtaDisk(256);
            machine.Device.Replace(0, disk);
            var (gone, found) = machine.NextChange();
            Assert.Empty(gone);
            var client = new BlockClient(Assert.Single(found));
            client.CheckBasics();
            machine.Disks[0].CheckBasics();
            machine.Device.Replace(0, null);
            Assert.Equal(Status.DeviceRemoved, client.Read(0, 1, out _));
            (gone, _) = machine.NextChange();
            Assert.Equal(found, gone);
            client.Requests.Stop();
        }

        machine.Disks[0].CheckBasics();
    }

    /// <summary>What is no disk is left alone, and the one that takes its place is not.</summary>
    [Fact]
    public void ADiskInThePlaceOfSomethingElseIsFound()
    {
        using var machine = new Machine(new SimulatedAtaDisk(64) { Signature = 0xEB14_0101 });
        Assert.Empty(machine.Disks);
        machine.Device.Replace(0, new SimulatedAtaDisk(64) { HasLongAddresses = false });
        machine.Device.Replace(0, new SimulatedAtaDisk(64));
        Assert.Single(machine.NextChange().Found);
    }

    /// <summary>Nobody waits the half minute that a disk may take to spin up for one that is out already.</summary>
    [Fact]
    public async Task ADiskPulledOutWhileItSpinsUpHoldsNothingUp()
    {
        using var machine = new Machine(true, false, null, null);
        var cancellation = TestContext.Current.CancellationToken;
        var resets = machine.Device.LinkResets;
        machine.Device.Replace(0, new SimulatedAtaDisk(64) { Fault = AhciFault.NeverReady });
        var change = Task.Run(machine.NextChange, cancellation);
        while (machine.Device.LinkResets == resets)
            await Task.Delay(1, cancellation);
        await Task.Delay(50, cancellation);
        machine.Device.Replace(1, new SimulatedAtaDisk(64));
        machine.Device.Replace(0, null);
        Assert.Single((await change.WaitAsync(TimeSpan.FromSeconds(10), cancellation)).Found);
    }

    /// <summary>The same disk is not found again while it stays in; whatever is plugged in later is.</summary>
    [Fact]
    public async Task AnEjectedDiskRestsUntilItIsTakenOut()
    {
        var disk = new SimulatedAtaDisk(64);
        using var machine = new Machine(true, false, disk, new SimulatedAtaDisk(64));
        Assert.Equal([0, -1], machine.Found.Select(machine.Controller.SlotOf));
        Assert.Equal(Status.Ok, machine.Disks[0].Write(0, Filled(1)));
        machine.Disks[0].Requests.Stop();
        machine.Controller.PowerOff(machine.Found[0]);
        Assert.True(disk.IsInStandby);
        Assert.Equal(disk.Data, disk.Durable);
        Assert.False(machine.Device.IsListRunning(0));
        Assert.Equal(-1, machine.Controller.SlotOf(machine.Found[0]));

        var change = Task.Run(machine.NextChange, TestContext.Current.CancellationToken);
        await Task.Delay(1500, TestContext.Current.CancellationToken);      // longer than it takes to look again
        Assert.False(change.IsCompleted);
        machine.Device.Replace(0, null);
        machine.Device.Replace(0, disk);
        var (gone, found) = await change;
        Assert.Empty(gone);
        Assert.Equal(Status.Ok, new BlockClient(Assert.Single(found)).Read(0, 1, out var back));
        Assert.Equal(Filled(1), back);
    }

    [Fact]
    public async Task ARequestUnderWayEndsWhenItsDiskIsPulledOut()
    {
        var slow = new SimulatedAtaDisk(64);
        using var machine = new Machine(slow, new SimulatedAtaDisk(512));
        slow.Fault = AhciFault.Hangs;
        var cancellation = TestContext.Current.CancellationToken;
        var before = machine.Device.Commands;
        var request = Task.Run(() => machine.Disks[0].Write(0, Filled(1)), cancellation);
        while (machine.Device.Commands == before)
            await Task.Delay(1, cancellation);
        machine.Device.Replace(0, null);
        Assert.Equal(Status.DeviceRemoved, await request.WaitAsync(TimeSpan.FromSeconds(10), cancellation));
        Assert.Equal([machine.Found[0]], machine.NextChange().Gone);
        machine.Disks[1].CheckBasics();
    }

    /// <summary>
    /// Disks come, go, are swapped and ejected on three ports in any order while each is written to. Every write says who made it, so
    /// none may be on a disk that its client was not given.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task DisksComeAndGoInAnyOrder(int seed)
    {
        const int ports = 3;
        const int swapMilliseconds = 30;
        var cancellation = TestContext.Current.CancellationToken;
        var random = new Random(seed);
        var made = new List<SimulatedAtaDisk>();
        using var machine = new Machine(true, false, new SimulatedAtaDisk?[ports]);
        var served = new Dictionary<IDisk, (BlockClient Client, Task Writer)>();
        byte next = 0;
        var isDone = false;
        var watcher = Task.Run(async () =>
        {
            while (!isDone)
            {
                var (gone, found) = machine.NextChange();
                foreach (var disk in gone)
                {
                    if (!served.Remove(disk, out var old))
                        continue;
                    old.Client.Requests.Stop();
                    await old.Writer;
                }

                foreach (var disk in found)
                {
                    var client = new BlockClient(disk);
                    var mark = ++next;
                    served[disk] = (client, Task.Run(() =>
                    {
                        while (client.Write((ulong)(mark % 60), Filled(mark)) == Status.Ok)
                            Thread.Yield();
                    }, cancellation));
                }
            }
        }, cancellation);

        for (var step = 0; step < 60; step++)
        {
            SimulatedAtaDisk? disk = null;
            if (random.Next(3) != 0)
                made.Add(disk = new SimulatedAtaDisk(64, serial: "DK-" + step));
            // Out, and in a moment later: nobody swaps a disk between the driver's last look and its command.
            var port = random.Next(ports);
            machine.Device.Replace(port, null);
            await Task.Delay(swapMilliseconds, cancellation);
            if (disk is not null)
                machine.Device.Replace(port, disk);
            await Task.Delay(random.Next(12), cancellation);
        }

        // Whatever happened, each port ends up with the disk that is in it.
        var last = Enumerable.Range(0, ports).Select(port => new SimulatedAtaDisk(64, serial: "LAST-" + port)).ToArray();
        for (var port = 0; port < ports; port++)
            machine.Device.Replace(port, null);
        await Task.Delay(swapMilliseconds, cancellation);
        for (var port = 0; port < ports; port++)
            machine.Device.Replace(port, last[port]);
        var deadline = Environment.TickCount64 + 20_000;
        while (!last.All(disk => disk.Data.Any(b => b != 0)) && Environment.TickCount64 < deadline && !watcher.IsCompleted)
            await Task.Delay(5, cancellation);
        if (watcher.IsCompleted)
            await watcher;          // says why
        Assert.All(last, disk => Assert.Contains(disk.Data, b => b != 0));
        isDone = true;
        machine.Device.Replace(0, null);
        await watcher.WaitAsync(TimeSpan.FromSeconds(20), cancellation);
        foreach (var (client, writer) in served.Values)
        {
            client.Requests.Stop();
            await writer;
        }

        // Each client's mark is on one disk at most, and each disk has at most one client's.
        var marks = made.Concat(last).Select(disk => disk.Data.Where(b => b != 0).Distinct().ToArray()).ToArray();
        Assert.All(marks, one => Assert.True(one.Length <= 1));
        Assert.Equal(marks.Sum(one => one.Length), marks.SelectMany(one => one).Distinct().Count());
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

    /// <summary>#109: the controller forgot everything, and the same sessions go on. A port that was empty can have a disk now.</summary>
    [Fact]
    public async Task DisksGoOnAfterASleep()
    {
        var disk = new SimulatedAtaDisk(64);
        using var machine = new Machine(disk, null);
        for (var i = 1; i <= 3; i++)
        {
            Assert.Equal(Status.Ok, machine.Disks[0].Write((ulong)i, Filled((byte)i)));
            machine.Controller.Suspend();
            Assert.False(machine.Device.IsRunning(0));
            var reading = Task.Run(() => (machine.Disks[0].Read((ulong)i, 1, out var data), data));
            machine.Device.LosePower(0, disk);
            machine.Controller.Resume();
            Assert.Equal((Status.Ok, i), (await reading is var (status, back) ? (status, back[0]) : default));
            Assert.True(machine.Device.IsListening);
        }

        machine.Controller.Suspend();
        machine.Device.LosePower(1, new SimulatedAtaDisk(32));
        machine.Controller.Resume();
        var (gone, found) = machine.NextChange();
        Assert.Empty(gone);
        Assert.Equal(32UL, Assert.Single(found).Blocks);
    }

    /// <summary>What was asked of the old disk never reaches the one in its place, which is a disk of its own.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADiskThatWasSwappedDuringASleepIsGone(bool hasOther)
    {
        using var machine = new Machine(new SimulatedAtaDisk(64));
        var other = hasOther ? new SimulatedAtaDisk(48) : null;
        machine.Controller.Suspend();
        machine.Device.LosePower(0, other);
        machine.Controller.Resume();
        Assert.Equal(Status.DeviceRemoved, machine.Disks[0].Write(0, Filled(9)));
        var (gone, found) = machine.NextChange();
        Assert.Same(machine.Found[0], Assert.Single(gone));
        Assert.Empty(found);
        if (!hasOther)
            return;
        Assert.All(other!.Data, each => Assert.Equal(0, each));
        (_, found) = machine.NextChange();
        Assert.Equal(48UL, Assert.Single(found).Blocks);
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
            Device = new SimulatedAhci(memory, disks) { HotPlugPorts = 1 };
            _alerts = [.. disks.Select(_ => new HostIrq()), new HostIrq()];
            // An impatient wait takes no time; the simulated controller has finished by then, or never will.
            Assert.Equal(Status.Ok, AhciController.Open(Device, (bytes, _) => memory.Allocate(bytes),
                port => impatient ? BlockClient.Impatient() : new CompletionWait(interrupts ? Alert(port).Wait : null),
                port => Alert(port).Raise(), interrupts, out var controller));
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
            Found = [.. found];
            Disks = [.. found.Select(disk => new BlockClient(disk))];
        }

        public IDisk[] Found { get; }

        public (List<IDisk> Gone, List<IDisk> Found) NextChange()
        {
            var gone = new List<IDisk>();
            var found = new List<IDisk>();
            Assert.Equal(Status.Ok, Controller.WaitForChanges(gone, found));
            return (gone, found);
        }

        private HostIrq Alert(int port) => port == AhciController.Watcher ? _alerts[^1] : _alerts[port];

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
