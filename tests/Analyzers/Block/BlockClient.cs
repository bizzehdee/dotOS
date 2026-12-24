using DotKernel.Abi;
using DotKernel.Drivers.Block;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.Sdk.Testing;
using Xunit;

namespace DotKernel.Tests.Analyzers.Block;

/// <summary>These tests count the memory objects that are left, so they take turns.</summary>
[CollectionDefinition(Name)]
public sealed class BlockCollection
{
    public const string Name = "Block drivers";
}

/// <summary>A client of a disk driver (#70), through the generated proxy and dispatcher as between processes.</summary>
internal sealed class BlockClient
{
    private readonly BlockDeviceProxy _device;

    public BlockClient(IDisk disk)
    {
        Requests = new BlockRequests(disk);
        _device = new BlockDeviceProxy(HostIpc.Serve(new BlockDeviceDispatcher(Requests)));
        Assert.Equal(Status.Ok, _device.GetGeometry(out var blocks, out var blockBytes, out var maxBlocks, out var isReadOnly));
        (Blocks, BlockBytes, MaxBlocks, IsReadOnly) = (blocks, (int)blockBytes, maxBlocks, isReadOnly);
    }

    public BlockRequests Requests { get; }

    public ulong Blocks { get; }

    public int BlockBytes { get; }

    public uint MaxBlocks { get; }

    public bool IsReadOnly { get; }

    /// <summary>A wait that never gets an interrupt and takes no time, for a device that never answers.</summary>
    public static CompletionWait Impatient() => new(_ => Status.TimedOut);

    public Status Read(ulong block, uint count, out byte[] data) => Move(block, count, null, out data);

    public Status Write(ulong block, byte[] data) => Move(block, (uint)(data.Length / BlockBytes), data, out _);

    public Status Flush() => _device.Flush();

    /// <summary>What any disk must do: give back what was written, refuse what it has not, and lose no memory.</summary>
    public void CheckBasics()
    {
        var live = PageBuffer.Live;
        var random = new Random(7);
        foreach (var count in new[] { 1u, 2u, MaxBlocks / 2 + 1, MaxBlocks })
        {
            var data = new byte[count * (uint)BlockBytes];
            random.NextBytes(data);
            foreach (var block in new[] { 0UL, 3UL, Blocks - count })
            {
                Assert.Equal(Status.Ok, Write(block, data));
                Assert.Equal(Status.Ok, Read(block, count, out var back));
                Assert.Equal(data, back);
            }
        }

        Assert.Equal(Status.Ok, _device.Barrier());
        Assert.Equal(Status.Ok, Flush());
        var one = new byte[BlockBytes];
        Assert.Equal(Status.InvalidArgument, Read(Blocks, 1, out _));
        Assert.Equal(Status.InvalidArgument, Read(Blocks - 1, 2, out _));
        Assert.Equal(Status.InvalidArgument, Read(ulong.MaxValue, 1, out _));
        Assert.Equal(Status.InvalidArgument, Read(0, 0, out _));
        Assert.Equal(Status.InvalidArgument, Read(0, MaxBlocks + 1, out _));
        Assert.Equal(Status.InvalidArgument, Write(Blocks, one));

        // A buffer smaller than the request, one that is none, and one that is gone.
        var small = PageBuffer.Allocate(1, out _);
        Assert.Equal(Status.InvalidArgument, _device.Read(0, (uint)(PageBuffer.PageBytes / BlockBytes) + 1, small.Detach(), out var returned));
        Assert.True(returned.IsValid);
        Assert.Equal(Status.Ok, returned.Close());
        Assert.NotEqual(Status.Ok, _device.Read(0, 1, returned, out var none));
        Assert.False(none.IsValid);
        Assert.NotEqual(Status.Ok, _device.Write(0, 1, default, out _));
        Assert.Equal(live, PageBuffer.Live);
    }

    private Status Move(ulong block, uint count, byte[]? data, out byte[] read)
    {
        read = [];
        var bytes = (int)Math.Min(count * (long)BlockBytes, 1 << 20);
        var buffer = PageBuffer.Allocate(bytes / PageBuffer.PageBytes + 1, out _);
        if (data is not null)
            Assert.Equal(Status.Ok, buffer.Write(0, data));
        var memory = buffer.Detach();
        var status = data is null ? _device.Read(block, count, memory, out var returned) : _device.Write(block, count, memory, out returned);

        // The memory comes back whatever happened.
        Assert.Equal(memory.Handle, returned.Handle);
        buffer = PageBuffer.Open(returned, out var opened);
        Assert.Equal(Status.Ok, opened);
        if (status == Status.Ok && data is null)
        {
            read = new byte[bytes];
            Assert.Equal(Status.Ok, buffer.Read(0, read));
        }

        buffer.Close();
        return status;
    }
}
