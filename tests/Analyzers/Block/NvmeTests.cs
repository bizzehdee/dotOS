using DotOS.Abi;
using DotOS.Drivers.Block;
using DotOS.Drivers.Block.Nvme;
using DotOS.Sdk.Testing;
using Xunit;

namespace DotOS.Tests.Analyzers.Block;

/// <summary>The NVMe driver (#70) against a simulated controller.</summary>
[Collection(BlockCollection.Name)]
public sealed class NvmeTests
{
    [Fact]
    public void EachNamespaceIsADiskOfItsOwn()
    {
        var small = new SimulatedNamespace(1, 4096);
        var large = new SimulatedNamespace(7, 512, shift: 12);
        var (_, disks) = Start(new HostMemory(), small, large);
        Assert.Equal([(512, 4096UL, 256u), (4096, 512UL, 32u)], disks.Select(d => (d.BlockBytes, d.Blocks, d.MaxBlocks)));
        disks[0].CheckBasics();
        Assert.All(large.Data, b => Assert.Equal(0, b));
        disks[1].CheckBasics();
        Assert.Equal(small.Data, small.Durable);
        Assert.Equal(large.Data, large.Durable);
        Assert.Equal(Status.Ok, disks[0].Write(0, Filled(1)));
        Assert.NotEqual(small.Data, small.Durable);
    }

    [Theory]
    [InlineData(0, 256)]
    [InlineData(1, 16)]
    [InlineData(9, 256)]
    public void ARequestIsNoLargerThanTheControllerTakes(byte limit, uint blocks)
    {
        var memory = new HostMemory();
        var (_, disks) = Start(memory, new SimulatedNvme(memory, new SimulatedNamespace(1, 1024)) { MaxTransfer = limit });
        Assert.Equal(blocks, disks[0].MaxBlocks);
        disks[0].CheckBasics();
    }

    /// <summary>A write-protected one is served; those with metadata, or with blocks over 4 KiB, are not.</summary>
    [Fact]
    public void OnlyUsableNamespacesAreServed()
    {
        var (_, disks) = Start(new HostMemory(), new SimulatedNamespace(1, 64, metadata: 8), new SimulatedNamespace(2, 64, shift: 13),
            new SimulatedNamespace(3, 64) { IsReadOnly = true });
        var disk = Assert.Single(disks);
        Assert.True(disk.IsReadOnly);
        Assert.Equal(Status.MissingRights, disk.Write(0, new byte[512]));
        Assert.Equal(Status.Ok, disk.Read(0, 1, out _));
    }

    [Fact]
    public void AControllerWithoutTheActiveListIsAskedForEachNamespace()
    {
        var memory = new HostMemory();
        var (_, disks) = Start(memory, new SimulatedNvme(memory, new SimulatedNamespace(1, 64), new SimulatedNamespace(2, 32)) { Fault = NvmeFault.NoActiveList });
        Assert.Equal([64UL, 32UL], disks.Select(d => d.Blocks));
    }

    [Fact]
    public void AnErrorIsReportedAndTheRestGoesOn()
    {
        var space = new SimulatedNamespace(1, 64) { BadBlock = 9 };
        var (device, disks) = Start(new HostMemory(), space);
        Assert.Equal(Status.DeviceError, disks[0].Read(8, 4, out _));
        Assert.Equal(Status.Ok, disks[0].Read(10, 4, out _));
        Assert.Equal(1, device.Starts);
    }

    [Theory]
    [InlineData(NvmeFault.IoHangs, Status.TimedOut)]
    [InlineData(NvmeFault.WrongCommand, Status.DeviceError)]
    public void AControllerThatFailsACommandIsReset(NvmeFault fault, Status expected)
    {
        var memory = new HostMemory();
        var device = new SimulatedNvme(memory, new SimulatedNamespace(1, 64));
        var (_, disks) = Start(memory, device, BlockClient.Impatient());
        Assert.Equal(Status.Ok, disks[0].Write(3, Filled(3)));
        device.Fault = fault;
        Assert.Equal(expected, disks[0].Read(3, 1, out _));
        device.Fault = NvmeFault.None;
        Assert.Equal(2, device.Starts);
        Assert.Equal(Status.Ok, disks[0].Read(3, 1, out var back));
        Assert.Equal(Filled(3), back);
    }

    /// <summary>Its memory may still be the controller's, so nothing is ever given to it again.</summary>
    [Fact]
    public void AControllerThatCannotBeResetIsUsedNoMore()
    {
        var memory = new HostMemory();
        var device = new SimulatedNvme(memory, new SimulatedNamespace(1, 64));
        var (_, disks) = Start(memory, device, BlockClient.Impatient());
        device.Fault = NvmeFault.Hangs;
        Assert.Equal(Status.TimedOut, disks[0].Read(0, 1, out _));
        device.Fault = NvmeFault.None;
        var before = device.IoCommands;
        Assert.Equal(Status.DeviceError, disks[0].Read(0, 1, out _));
        Assert.Equal(before, device.IoCommands);
    }

    [Theory]
    [InlineData(NvmeFault.NeverReady, Status.TimedOut)]
    [InlineData(NvmeFault.Fatal, Status.DeviceError)]
    [InlineData(NvmeFault.Hangs, Status.TimedOut)]
    public void AControllerThatDoesNotStartIsReported(NvmeFault fault, Status expected)
    {
        var memory = new HostMemory();
        var device = new SimulatedNvme(memory, new SimulatedNamespace(1, 64)) { Fault = fault };
        Assert.Equal(Status.Ok, NvmeController.Open(device, memory.Allocate, BlockClient.Impatient(), true, out var controller));
        var disks = new List<IDisk>();
        Assert.Equal(expected, controller!.FindDisks(disks));
        Assert.Empty(disks);
    }

    /// <summary>#169: one that the last driver left running is stopped before it may reach memory.</summary>
    [Fact]
    public void AControllerReachesNoMemoryUntilItIsStopped()
    {
        var memory = new HostMemory();
        var (device, _) = Start(memory, new SimulatedNamespace(1, 64));
        Assert.True(device.IsEnabled);
        var calls = 0;
        Assert.Equal(Status.Ok, NvmeController.Open(device, memory.Allocate, new CompletionWait(device.Interrupt.Wait), true, out var controller, () =>
        {
            Assert.False(device.IsEnabled);
            calls++;
        }));
        Assert.Equal(0, calls);
        Assert.Equal(Status.Ok, controller!.FindDisks([]));
        Assert.Equal(1, calls);
    }

    /// <summary>Only its own request ends, and the controller is reset before the memory is used for the other namespace.</summary>
    [Fact]
    public async Task StoppingOneNamespaceLeavesTheOther()
    {
        var other = new SimulatedNamespace(2, 64);
        var (device, disks) = Start(new HostMemory(), new SimulatedNamespace(1, 64), other);
        device.Fault = NvmeFault.IoHangs;
        var cancellation = TestContext.Current.CancellationToken;
        var request = Task.Run(() => disks[0].Read(0, 1, out _), cancellation);
        while (device.IoCommands == 0)
            await Task.Delay(1, cancellation);
        disks[0].Requests.Stop();
        Assert.Equal(Status.DeviceRemoved, await request.WaitAsync(TimeSpan.FromSeconds(10), cancellation));
        device.Fault = NvmeFault.None;
        Assert.Equal(Status.Ok, disks[1].Write(0, Filled(4)));
        Assert.Equal(2, device.Starts);
        Assert.Equal(Filled(4), other.Data[..512]);
    }

    /// <summary>#234: from each state into the next that takes no requests, after 50 times the way in and out, and never into one that takes long to leave.</summary>
    [Fact]
    public void AControllerIsToldWhenToSavePower()
    {
        var memory = new HostMemory();
        var device = new SimulatedNvme(memory, new SimulatedNamespace(1, 64))
        {
            HasEvents = true,
            PowerStates = [(true, 0, 0), (true, 100, 100), (false, 200, 1_010), (false, 0, 0), (false, 2_000, 8_000), (false, 5_000, 45_001)],
        };
        var (_, disks) = Start(memory, device);
        (int, uint)[] expected = [(2, 61), (2, 61), (4, 500), (4, 500), (0, 0), (0, 0)];
        Assert.Equal(expected, device.Transitions![..6]);
        Assert.All(device.Transitions[6..], each => Assert.Equal((0, 0u), each));

        // It is set again after a reset, and requests go on.
        device.Fault = NvmeFault.WrongCommand;
        disks[0].Read(0, 1, out _);
        device.Fault = NvmeFault.None;
        Assert.Equal(Status.Ok, disks[0].Read(0, 1, out _));
        Assert.True(device.Starts > 1);
        Assert.Equal(expected, device.Transitions![..6]);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 60_000)]
    public void OneThatDoesNotSavePowerWorksAllTheSame(bool refuses, uint latency)
    {
        var memory = new HostMemory();
        var device = new SimulatedNvme(memory, new SimulatedNamespace(1, 64))
        {
            RefusesTransitions = refuses,
            PowerStates = refuses || latency != 0 ? [(true, 0, 0), (false, 100, latency)] : [],
        };
        var (_, disks) = Start(memory, device);
        Assert.Equal(Status.Ok, disks[0].Write(1, Filled(3)));
        Assert.Null(device.Transitions);
    }

    [Fact]
    public void OneThatDoesNotAnswerThatIsResetAndDoesWithout()
    {
        var memory = new HostMemory();
        var device = new SimulatedNvme(memory, new SimulatedNamespace(1, 64)) { Fault = NvmeFault.TransitionsHang, PowerStates = [(true, 0, 0), (false, 100, 100)] };
        var (_, disks) = Start(memory, device, BlockClient.Impatient());
        Assert.Equal(2, device.Starts);
        Assert.Equal(Status.Ok, disks[0].Write(1, Filled(3)));
    }

    /// <summary>#109: told to shut down before, set up again after, and the same sessions go on.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AControllerGoesOnAfterASleep(bool hasEvents)
    {
        var memory = new HostMemory();
        var space = new SimulatedNamespace(1, 64);
        var device = new SimulatedNvme(memory, space) { HasEvents = hasEvents, PowerStates = [(true, 0, 0), (false, 100, 100)] };
        var (controller, client) = StartOne(memory, device);
        for (var i = 1; i <= 3; i++)
        {
            Assert.Equal(Status.Ok, client.Write((ulong)i, Filled((byte)i)));
            controller.Suspend();
            Assert.True(device.WasShutDown);
            Assert.False(device.IsEnabled);
            Assert.Equal(space.Data, space.Durable);
            var reading = Task.Run(() => (client.Read((ulong)i, 1, out var data), data));
            device.LosePower(space);
            controller.Resume();
            Assert.Equal((Status.Ok, i), (await reading is var (status, back) ? (status, back[0]) : default));
            Assert.NotNull(device.Transitions);
        }
    }

    /// <summary>Another drive in its place gets nothing that was meant for the first. With an identifier of its own a namespace is known anywhere.</summary>
    [Theory]
    [InlineData("two", 0ul, 0ul, 64, false)]
    [InlineData("two", 5ul, 6ul, 64, false)]
    [InlineData("two", 5ul, 5ul, 64, true)]
    [InlineData("one", 0ul, 0ul, 32, false)]
    [InlineData("one", 5ul, 6ul, 64, false)]
    public void ADriveThatWasReplacedDuringASleepIsAnother(string name, ulong before, ulong after, int blocks, bool isSame)
    {
        var memory = new HostMemory();
        var device = new SimulatedNvme(memory, new SimulatedNamespace(1, 64, unique: before));
        var (controller, client) = StartOne(memory, device);
        controller.Suspend();
        var other = new SimulatedNamespace(1, blocks, unique: after);
        device.LosePower(other);
        device.Name = name;
        controller.Resume();
        Assert.Equal(isSame ? Status.Ok : Status.DeviceRemoved, client.Write(0, Filled(9)));
        Assert.Equal(isSame ? 9 : 0, other.Data[0]);
    }

    /// <summary>#109: one that cannot save power itself is turned off when nothing asks for anything, and the next request finds it as it was.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AControllerIsOffWhileNothingUsesIt(bool hasEvents)
    {
        var memory = new HostMemory();
        var space = new SimulatedNamespace(1, 64);
        var device = new SimulatedNvme(memory, space) { HasEvents = hasEvents };
        var turnedOff = 0;
        Assert.Equal(Status.Ok, NvmeController.Open(device, memory.Allocate, new CompletionWait(device.Interrupt.Wait), true, out var controller, null, isOn =>
        {
            Assert.Equal(isOn, device.IsOff);
            Assert.False(!isOn && device.IsEnabled);
            device.IsOff = !isOn;
            Volatile.Write(ref turnedOff, turnedOff + (isOn ? 0 : 1));
        }));
        var disks = new List<IDisk>();
        Assert.Equal(Status.Ok, controller!.FindDisks(disks));
        controller.IdleMilliseconds = 1;
        var client = new BlockClient(Assert.Single(disks));
        List<IDisk> gone = [], found = [];
        var watcher = Task.Run(() => controller.WaitForChanges(gone, found));
        for (var i = 1; i <= 5; i++)
        {
            Assert.Equal(Status.Ok, client.Write((ulong)i, Filled((byte)i)));
            SeeOff();
            Assert.Equal(space.Data, space.Durable);
            Assert.Equal(Status.Ok, client.Read((ulong)i, 1, out var data));
            Assert.Equal(Filled((byte)i), data);
        }

        // Also a machine that sleeps, or stops, while it is off.
        SeeOff();
        controller.Suspend();
        device.LosePower(space);
        controller.Resume();
        Assert.Equal(Status.Ok, client.Read(1, 1, out _));
        controller.Cancel();
        Assert.Equal(Status.DeviceRemoved, await watcher.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        controller.Stop(false);
        Assert.False(device.IsOff);
        Assert.Empty(gone);
        Assert.Empty(found);

        // Since the last request.
        void SeeOff()
        {
            var before = Volatile.Read(ref turnedOff);
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref turnedOff) > before, TimeSpan.FromSeconds(20)) || device.IsOff);
        }
    }

    private static (NvmeController, BlockClient) StartOne(HostMemory memory, SimulatedNvme device)
    {
        Assert.Equal(Status.Ok, NvmeController.Open(device, memory.Allocate, new CompletionWait(device.Interrupt.Wait), true, out var controller));
        var disks = new List<IDisk>();
        Assert.Equal(Status.Ok, controller!.FindDisks(disks));
        return (controller, new BlockClient(Assert.Single(disks)));
    }

    [Fact]
    public void StoppingShutsTheControllerDown()
    {
        var memory = new HostMemory();
        var space = new SimulatedNamespace(1, 64);
        var device = new SimulatedNvme(memory, space);
        Assert.Equal(Status.Ok, NvmeController.Open(device, memory.Allocate, new CompletionWait(device.Interrupt.Wait), true, out var controller));
        var disks = new List<IDisk>();
        Assert.Equal(Status.Ok, controller!.FindDisks(disks));
        Assert.Equal(Status.Ok, new BlockClient(disks[0]).Write(0, Filled(2)));
        controller.Cancel();
        controller.Stop(false);
        Assert.True(device.WasShutDown);
        Assert.False(device.IsEnabled);
        Assert.Equal(space.Data, space.Durable);
    }

    /// <summary>Its registers read as all ones: no wait may go on for ever, and none is touched when it stops.</summary>
    [Fact]
    public void AControllerThatWentAwayEndsItsRequests()
    {
        var memory = new HostMemory();
        var device = new SimulatedNvme(memory, new SimulatedNamespace(1, 64));
        var (_, disks) = Start(memory, device, BlockClient.Impatient());
        device.Gone = true;
        Assert.NotEqual(Status.Ok, disks[0].Read(0, 1, out _));
        Assert.Equal(Status.NotImplemented, NvmeController.Open(device, memory.Allocate, BlockClient.Impatient(), true, out _));
    }

    /// <summary>Added, deleted and resized while another is used.</summary>
    [Fact]
    public void NamespacesComeGoAndChange()
    {
        var stays = new SimulatedNamespace(1, 64, unique: 1);
        var (device, controller, first) = StartWatched(stays, new SimulatedNamespace(2, 64, unique: 2));
        var client = new BlockClient(first[0]);
        Assert.Equal(Status.Ok, client.Write(0, Filled(1)));

        device.Change(stays, new SimulatedNamespace(2, 512, unique: 2), new SimulatedNamespace(5, 32, unique: 5));
        Assert.Equal(Status.Ok, client.Write(1, Filled(1)));
        var (gone, found) = Next(controller);
        Assert.Equal([first[1]], gone);
        Assert.Empty(found);
        (gone, found) = Next(controller);
        Assert.Empty(gone);
        Assert.Equal([512UL, 32UL], found.Select(d => d.Blocks));
        new BlockClient(found[0]).CheckBasics();

        device.Change(stays);
        Assert.Equal(found, Next(controller).Gone);
        Assert.Equal(Status.Ok, client.Read(1, 1, out var back));
        Assert.Equal(Filled(1), back);
        Assert.Equal(1, device.Starts);
    }

    /// <summary>
    /// Another namespace with the same number and size: the next request already must not reach it, though nobody has looked yet. The
    /// same holds when the controller was reset in between and forgot to say so.
    /// </summary>
    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(1, 2, false)]
    [InlineData(1, 2, true)]
    public void ANamespaceMadeAgainIsNotTakenForTheFirst(ulong before, ulong after, bool duringAReset)
    {
        var (device, controller, first) = StartWatched(BlockClient.Impatient(), new SimulatedNamespace(1, 64, unique: before));
        var client = new BlockClient(first[0]);
        Assert.Equal(Status.Ok, client.Write(0, Filled(1)));
        var second = new SimulatedNamespace(1, 64, unique: after);
        if (duringAReset)
        {
            device.Starting = () => device.Change(second);
            device.Fault = NvmeFault.IoHangs;
            Assert.Equal(Status.TimedOut, client.Read(0, 1, out _));
            device.Fault = NvmeFault.None;
        }
        else
        {
            device.Change(second);
        }

        Assert.Equal(Status.DeviceRemoved, client.Write(0, Filled(1)));
        Assert.Equal(Status.DeviceRemoved, client.Read(0, 1, out _));
        Assert.Equal(Status.DeviceRemoved, client.Flush());
        Assert.All(second.Data, b => Assert.Equal(0, b));
        Assert.Equal(first, Next(controller).Gone);
        Assert.Equal(Status.Ok, new BlockClient(Assert.Single(Next(controller).Found)).Write(0, Filled(2)));
        Assert.Equal(Filled(2), second.Data[..512]);
    }

    /// <summary>With a unique identifier it is known to be the same one; and other events are none of the driver's.</summary>
    [Fact]
    public void WhatDoesNotMatterChangesNothing()
    {
        var (device, controller, first) = StartWatched(new SimulatedNamespace(1, 64, unique: 1));
        var client = new BlockClient(first[0]);
        for (byte i = 1; i < 40; i++)
        {
            if (i % 2 == 0)
                device.Touch(1);
            else
                device.ReportOther(1 << 8 | 1);
            Assert.Equal(Status.Ok, client.Write(0, Filled(i)));
        }

        controller.Cancel();
        List<IDisk> gone = [], found = [];
        Assert.Equal(Status.DeviceRemoved, controller.WaitForChanges(gone, found));
        Assert.Empty(gone.Concat(found));
        Assert.Equal(1, device.Starts);
    }

    [Fact]
    public void AControllerWithoutEventsIsNotWatched()
    {
        var memory = new HostMemory();
        var device = new SimulatedNvme(memory, new SimulatedNamespace(1, 64));
        Assert.Equal(Status.Ok, NvmeController.Open(device, memory.Allocate, new CompletionWait(device.Interrupt.Wait), true, out var controller));
        Assert.Equal(Status.Ok, controller!.FindDisks([]));
        Assert.Equal(Status.NotImplemented, controller.WaitForChanges([], []));
    }

    /// <summary>In any order while each is written to: no write reaches a namespace that its client was not given.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task NamespacesComeAndGoInAnyOrder(int seed)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var random = new Random(seed);
        var (device, controller, _) = StartWatched();
        var made = new List<SimulatedNamespace>();
        var current = new SimulatedNamespace?[4];
        var served = new Dictionary<IDisk, (BlockClient Client, Task Writer)>();
        byte next = 0;
        var isDone = false;
        var watcher = Task.Run(async () =>
        {
            while (!isDone)
            {
                var (gone, found) = Next(controller);
                foreach (var disk in gone)
                {
                    Assert.True(served.Remove(disk, out var old));
                    old.Client.Requests.Stop();
                    await old.Writer;
                }

                foreach (var disk in found)
                {
                    var client = new BlockClient(disk);
                    var mark = ++next;
                    served[disk] = (client, Task.Run(() =>
                    {
                        // Refused by the controller itself when it went a moment ago.
                        while (client.Write(mark % 60u, Filled(mark)) is Status.Ok or Status.DeviceError)
                            Thread.Yield();
                    }, cancellation));
                }
            }
        }, cancellation);

        void Put(int place, SimulatedNamespace? space)
        {
            current[place] = space;
            if (space is not null)
                made.Add(space);
            device.Change([.. current.OfType<SimulatedNamespace>()]);
        }

        for (var step = 0; step < 40; step++)
        {
            var place = random.Next(current.Length);
            // One is deleted before another gets its number, as the controller requires; its writer is still at it.
            Put(place, null);
            await Task.Delay(20, cancellation);     // nor is it made between the driver's last look and its command
            if (random.Next(3) != 0)
                Put(place, new SimulatedNamespace((uint)place + 1, 64));
            await Task.Delay(random.Next(80), cancellation);
        }

        var last = Enumerable.Range(0, current.Length).Select(place => new SimulatedNamespace((uint)place + 1, 64)).ToArray();
        for (var place = 0; place < current.Length; place++)
            Put(place, null);
        await Task.Delay(20, cancellation);
        for (var place = 0; place < current.Length; place++)
            Put(place, last[place]);
        var deadline = Environment.TickCount64 + 20_000;
        while (!last.All(space => space.Data.Any(b => b != 0)) && Environment.TickCount64 < deadline && !watcher.IsCompleted)
            await Task.Delay(5, cancellation);
        if (watcher.IsCompleted)
            await watcher;          // says why
        Assert.All(last, space => Assert.Contains(space.Data, b => b != 0));
        isDone = true;
        device.Change();
        await watcher.WaitAsync(TimeSpan.FromSeconds(20), cancellation);
        foreach (var (client, writer) in served.Values)
        {
            client.Requests.Stop();
            await writer;
        }

        var marks = made.Select(space => space.Data.Where(b => b != 0).Distinct().ToArray()).ToArray();
        Assert.All(marks, one => Assert.True(one.Length <= 1));
        Assert.Equal(marks.Sum(one => one.Length), marks.SelectMany(one => one).Distinct().Count());
        Assert.Equal(1, device.Starts);
    }

    private static (List<IDisk> Gone, List<IDisk> Found) Next(NvmeController controller)
    {
        List<IDisk> gone = [], found = [];
        Assert.Equal(Status.Ok, controller.WaitForChanges(gone, found));
        return (gone, found);
    }

    private static (SimulatedNvme, NvmeController, List<IDisk>) StartWatched(params SimulatedNamespace[] namespaces) => StartWatched(null, namespaces);

    private static (SimulatedNvme, NvmeController, List<IDisk>) StartWatched(CompletionWait? wait, params SimulatedNamespace[] namespaces)
    {
        var memory = new HostMemory();
        var device = new SimulatedNvme(memory, namespaces) { HasEvents = true };
        Assert.Equal(Status.Ok, NvmeController.Open(device, memory.Allocate, wait ?? new CompletionWait(device.Interrupt.Wait), true, out var controller));
        var disks = new List<IDisk>();
        Assert.Equal(Status.Ok, controller!.FindDisks(disks));
        return (device, controller, disks);
    }

    private static byte[] Filled(byte value) => [.. Enumerable.Repeat(value, 512)];

    private static (SimulatedNvme, BlockClient[]) Start(HostMemory memory, params SimulatedNamespace[] namespaces) =>
        Start(memory, new SimulatedNvme(memory, namespaces));

    private static (SimulatedNvme, BlockClient[]) Start(HostMemory memory, SimulatedNvme device, CompletionWait? wait = null)
    {
        Assert.Equal(Status.Ok, NvmeController.Open(device, memory.Allocate, wait ?? new CompletionWait(device.Interrupt.Wait), true, out var controller));
        var disks = new List<IDisk>();
        Assert.Equal(Status.Ok, controller!.FindDisks(disks));
        return (device, [.. disks.Select(disk => new BlockClient(disk))]);
    }
}
