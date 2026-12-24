using DotKernel.Abi;
using DotKernel.Drivers.Block;
using DotKernel.Drivers.Block.Nvme;
using DotKernel.Sdk.Testing;
using Xunit;

namespace DotKernel.Tests.Analyzers.Block;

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
