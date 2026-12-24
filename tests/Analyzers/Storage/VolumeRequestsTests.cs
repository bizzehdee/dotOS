using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.Sdk.Testing;
using DotKernel.StorageSubsystem;
using DotKernel.Tests.Analyzers.Block;
using Xunit;

namespace DotKernel.Tests.Analyzers.Storage;

/// <summary>Sessions to a disk's volumes (#71), through the generated proxy and dispatcher as between processes.</summary>
[Collection(BlockCollection.Name)]
public sealed class VolumeRequestsTests
{
    private readonly ModelDisk _disk = new(1000);
    private readonly VolumeRequests _requests;
    private ulong _now;
    private int _toldOfChanges;

    public VolumeRequestsTests()
    {
        Cached = new CachedDisk(_disk, 64, () => _now, () => _toldOfChanges++);
        _requests = new VolumeRequests(Cached,
        [
            new Volume(1, 100, 300, "", "", "", false),
            new Volume(2, 400, 50, "", "", "", false),
            new Volume(3, 500, 50, "", "", "", true),
        ]);
    }

    private CachedDisk Cached { get; }

    /// <summary>Everything asked for, at its edges and far out of range, lands in the volume or nowhere.</summary>
    [Fact]
    public void ASessionReachesItsVolumeAlone()
    {
        var volume = Open(1);
        Assert.Equal(Status.Ok, volume.GetGeometry(out var blocks, out var blockBytes, out var most, out var isReadOnly));
        Assert.Equal((50UL, 512u, 256u, false), (blocks, blockBytes, most, isReadOnly));
        Assert.Equal(Status.Ok, Write(volume, 0, 50));
        foreach (var (block, count) in new[]
        {
            (50UL, 1u), (49UL, 2u), (0UL, 51u), (0UL, 0u), (ulong.MaxValue, 1u), (ulong.MaxValue - 399, 1u), (ulong.MaxValue, 2u), (0UL, uint.MaxValue), (0UL, 257u),
        })
        {
            Assert.Equal(Status.InvalidArgument, Write(volume, block, count));
            Assert.Equal(Status.InvalidArgument, Read(volume, block, count));
        }

        Assert.Equal(Status.Ok, volume.Flush());
        for (var block = 0; block < 1000; block++)
            Assert.Equal(block is >= 400 and < 450 ? 0xAB : 0, _disk.Medium[block * 512]);
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(4UL)]
    [InlineData(ulong.MaxValue)]
    public void ABadgeOfNoVolumeReachesNothing(ulong badge)
    {
        var nobody = new BlockDeviceProxy(HostIpc.Serve(new BlockDeviceDispatcher(_requests), badge));
        Assert.Equal(Status.MissingRights, nobody.GetGeometry(out _, out _, out _, out _));
        Assert.Equal(Status.MissingRights, Read(nobody, 0, 1));
        Assert.Equal(Status.MissingRights, Write(nobody, 0, 1));
        Assert.Equal(Status.MissingRights, nobody.Flush());
        Assert.Equal(Status.MissingRights, nobody.Barrier());
    }

    [Fact]
    public void AReadOnlyVolumeRefusesWrites()
    {
        var volume = Open(2);
        Assert.Equal(Status.MissingRights, Write(volume, 0, 1));
        Assert.Equal(Status.Ok, Read(volume, 0, 50));
        Assert.Equal(0, _toldOfChanges);
    }

    /// <summary>Two sessions share the cache, and a flush through either is of both.</summary>
    [Fact]
    public void ChangesAreWrittenBackWhenTheyAreOld()
    {
        Assert.Equal(Status.Ok, Write(Open(0), 0, 8));
        _now = 60;
        Assert.Equal(Status.Ok, Write(Open(1), 0, 8));
        Assert.Equal(1, _toldOfChanges);
        Assert.Equal(Status.Ok, Cached.WriteBackIfDue(100, out var hasChanges));
        Assert.True(hasChanges);
        Assert.Empty(_disk.Writes);
        _now = 100;
        Assert.Equal(Status.Ok, Cached.WriteBackIfDue(100, out hasChanges));
        Assert.False(hasChanges);
        Assert.Equal(0xAB, _disk.Medium[100 * 512]);
        Assert.Equal(0xAB, _disk.Medium[400 * 512]);
        Assert.Equal(0, Cached.UnwrittenKiB());
    }

    /// <summary>A disk that is to be taken out (#72) has everything, and takes nothing more that would then be lost.</summary>
    [Fact]
    public void AReleasedDiskHasEverythingAndTakesNoMore()
    {
        var volume = Open(1);
        Assert.Equal(Status.Ok, Write(volume, 0, 8));
        Assert.Equal(Status.Ok, Cached.Release());
        Assert.Empty(_disk.Unsafe);
        Assert.Equal(0xAB, _disk.Medium[400 * 512]);
        Assert.Equal(0, Cached.UnwrittenKiB());
        Assert.Equal(Status.DeviceRemoved, Write(volume, 0, 8));
        Assert.Equal(Status.DeviceRemoved, Read(volume, 0, 8));
        Assert.Equal(Status.DeviceRemoved, volume.Barrier());
        Assert.Equal(Status.DeviceRemoved, volume.Flush());
        Assert.Equal(Status.Ok, Cached.WriteBackIfDue(0, out var hasChanges));
        Assert.False(hasChanges);
        Assert.Equal(Status.Ok, Cached.Release());
    }

    [Fact]
    public void ADiskThatCannotBeFlushedStaysInUse()
    {
        var volume = Open(1);
        Assert.Equal(Status.Ok, Write(volume, 0, 8));
        _disk.Fails = _ => Status.DeviceError;
        Assert.Equal(Status.DeviceError, Cached.Release());
        Assert.NotEqual(0, Cached.UnwrittenKiB());
        Assert.Equal(Status.Ok, Read(volume, 0, 8));
        _disk.Fails = _ => Status.Ok;
        Assert.Equal(Status.Ok, volume.Flush());
        Assert.Equal(Status.Ok, Write(volume, 8, 8));
        Assert.Equal(Status.Ok, Cached.Release());
        Assert.Equal(0xAB, _disk.Medium[408 * 512]);
    }

    private BlockDeviceProxy Open(int index) => new(HostIpc.Serve(new BlockDeviceDispatcher(_requests), VolumeRequests.BadgeFor(index)));

    private static Status Read(BlockDeviceProxy volume, ulong block, uint count) => Move(volume, block, count, false);

    private static Status Write(BlockDeviceProxy volume, ulong block, uint count) => Move(volume, block, count, true);

    // The memory comes back whatever happened.
    private static Status Move(BlockDeviceProxy volume, ulong block, uint count, bool isWrite)
    {
        var buffer = PageBuffer.Allocate(33, out _);
        var data = new byte[buffer.Length];
        Array.Fill(data, (byte)0xAB);
        buffer.Write(0, data);
        var memory = buffer.Detach();
        var status = isWrite ? volume.Write(block, count, memory, out var returned) : volume.Read(block, count, memory, out returned);
        Assert.Equal(memory.Handle, returned.Handle);
        Assert.Equal(Status.Ok, returned.Close());
        return status;
    }
}
