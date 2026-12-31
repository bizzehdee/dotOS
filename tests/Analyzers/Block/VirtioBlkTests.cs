using DotOS.Abi;
using DotOS.Drivers;
using DotOS.Drivers.Block;
using DotOS.Drivers.Block.VirtioBlk;
using DotOS.Ipc;
using DotOS.Sdk.Testing;
using Xunit;

namespace DotOS.Tests.Analyzers.Block;

/// <summary>The virtio-blk driver (#70) against the SDK's simulated disk.</summary>
[Collection(BlockCollection.Name)]
public sealed class VirtioBlkTests
{
    private const int Sectors = 4096;

    [Theory]
    [InlineData(0, 512)]
    [InlineData(512, 512)]
    [InlineData(4096, 4096)]
    public void ADiskIsReadWrittenAndFlushed(int configured, int expected)
    {
        var (device, client) = Open(blockBytes: configured);
        Assert.Equal((expected, (ulong)(Sectors * 512 / expected), 128 * 1024 / expected), (client.BlockBytes, client.Blocks, (int)client.MaxBlocks));
        client.CheckBasics();
        Assert.Equal(device.Data, device.Durable);
        Assert.Equal(Status.Ok, client.Write(1, Filled(expected, 0x5A)));
        Assert.NotEqual(device.Data, device.Durable);
        Assert.Equal(Filled(expected, 0x5A), device.Data[expected..(2 * expected)]);
    }

    [Fact]
    public void AReadOnlyDiskRefusesWrites()
    {
        var (device, client) = Open(features: SimulatedVirtioBlk.FeatureReadOnly);
        Assert.True(client.IsReadOnly);
        Assert.Equal(Status.MissingRights, client.Write(0, new byte[512]));
        Assert.Equal(Status.Ok, client.Read(0, 1, out _));
        Assert.Equal(Status.Ok, client.Flush());
        Assert.All(device.Data, b => Assert.Equal(0, b));
    }

    [Fact]
    public void ABadSectorIsAnErrorAndTheRestGoesOn()
    {
        var (device, client) = Open();
        device.BadSector = 5;
        Assert.Equal(Status.DeviceError, client.Read(4, 3, out _));
        Assert.Equal(Status.DeviceError, client.Write(5, new byte[512]));
        Assert.Equal(Status.Ok, client.Read(6, 3, out _));
    }

    /// <summary>The disk is reset, which takes the memory back from it, and then works again.</summary>
    [Fact]
    public void ADiskThatDoesNotAnswerIsReset()
    {
        var (device, client) = Open(wait: BlockClient.Impatient());
        device.Hangs = true;
        Assert.Equal(Status.TimedOut, client.Read(0, 1, out _));
        device.Hangs = false;
        Assert.Equal(Status.Ok, client.Write(7, Filled(512, 1)));
        Assert.Equal(Status.Ok, client.Read(7, 1, out var back));
        Assert.Equal(Filled(512, 1), back);
    }

    [Theory]
    [InlineData(VirtioFault.WrongRequest)]
    [InlineData(VirtioFault.TooLong)]
    [InlineData(VirtioFault.TooMany)]
    public void ADiskThatLiesIsReset(VirtioFault fault)
    {
        var (device, client) = Open();
        device.Fault = fault;
        Assert.Equal(Status.DeviceError, client.Read(0, 1, out _));
        device.Fault = VirtioFault.None;
        Assert.Equal(Status.Ok, client.Read(0, 1, out _));
    }

    /// <summary>Its memory may still be the device's, so nothing is ever given to it again.</summary>
    [Fact]
    public void ADiskThatCannotBeResetIsUsedNoMore()
    {
        var (device, client) = Open(wait: BlockClient.Impatient());
        device.Hangs = true;
        device.Fault = VirtioFault.StuckReset;
        Assert.Equal(Status.TimedOut, client.Read(0, 1, out _));
        var before = device.Notifications;
        Assert.Equal(Status.DeviceError, client.Read(0, 1, out _));
        Assert.Equal(before, device.Notifications);
    }

    [Theory]
    [InlineData(256)]
    [InlineData(8192)]
    [InlineData(1000)]
    public void ABlockSizeThatCannotBeServedIsRefused(int blockBytes)
    {
        var memory = new HostMemory();
        var device = new SimulatedVirtioBlk(memory, Sectors, blockBytes: blockBytes);
        Assert.Equal(Status.NotImplemented, OpenDisk(device, memory, new CompletionWait(null), out _));
    }

    /// <summary>A request in progress when the disk goes ends at once, and nothing reaches the device afterwards.</summary>
    [Fact]
    public async Task StoppingEndsTheRequestInProgress()
    {
        var (device, client) = Open();
        device.Hangs = true;
        var cancellation = TestContext.Current.CancellationToken;
        var request = Task.Run(() => client.Read(0, 1, out _), cancellation);
        while (device.Notifications == 0)
            await Task.Delay(1, cancellation);
        client.Requests.Stop();
        Assert.Equal(Status.DeviceRemoved, await request.WaitAsync(TimeSpan.FromSeconds(10), cancellation));
        var before = device.Notifications;
        Assert.Equal(Status.DeviceRemoved, client.Read(0, 1, out _));
        Assert.Equal(Status.DeviceRemoved, client.Flush());
        Assert.Equal(before, device.Notifications);
    }

    /// <summary>#109: what is asked for while the machine sleeps waits, and is done on the same session afterwards.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADiskGoesOnAfterASleepUnlessItIsAnother(bool isAnother)
    {
        var memory = new HostMemory();
        var device = new SimulatedVirtioBlk(memory, Sectors);
        Assert.Equal(Status.Ok, OpenDisk(device, memory, new CompletionWait(device.Interrupt.Wait), out var disk));
        var client = new BlockClient(disk!);
        Assert.Equal(Status.Ok, client.Write(3, Filled(512, 7)));
        client.Requests.Suspend();
        var before = device.Notifications;
        var reading = Task.Run(() => (client.Read(3, 1, out var data), data));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(before, device.Notifications);
        device.LosePower();
        if (isAnother)
            device.Features |= SimulatedVirtioBlk.FeatureReadOnly;
        Assert.Equal(isAnother ? Status.DeviceRemoved : Status.Ok, disk!.Restart());
        client.Requests.Resume();
        var (status, back) = await reading;
        Assert.Equal(isAnother ? Status.DeviceError : Status.Ok, status);
        if (!isAnother)
            Assert.Equal(Filled(512, 7), back);
    }

    private static byte[] Filled(int length, byte value) => [.. Enumerable.Repeat(value, length)];

    private static (SimulatedVirtioBlk, BlockClient) Open(int blockBytes = 0, ulong features = 0, CompletionWait? wait = null)
    {
        var memory = new HostMemory();
        var device = new SimulatedVirtioBlk(memory, Sectors, blockBytes: blockBytes);
        device.Features |= features;
        Assert.Equal(Status.Ok, OpenDisk(device, memory, wait ?? new CompletionWait(device.Interrupt.Wait), out var disk));
        return (device, new BlockClient(disk!));
    }

    private static Status OpenDisk(SimulatedVirtioBlk device, HostMemory memory, CompletionWait wait, out VirtioDisk? disk)
    {
        Assert.Equal(Status.Ok, VirtioPciDevice.Open(device.Configuration, device.Bar, out var transport));
        Assert.Equal(Status.Ok, transport!.UseMsiX(device.Interrupt.MsiAddress, device.Interrupt.MsiData));
        return VirtioDisk.Open(transport, memory.Allocate, 0, wait, out disk);
    }
}
