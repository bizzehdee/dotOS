using DotKernel.Abi;
using DotKernel.FileSystemSubsystem;
using DotKernel.Interfaces;
using DotKernel.Tests.Analyzers.Block;
using DotKernel.Tests.TestFileSystem;
using Xunit;

namespace DotKernel.Tests.Analyzers.FileSystem;

/// <summary>A volume that is to be let go (#72): nobody loses what was written, and when it stays everything goes on.</summary>
[Collection(BlockCollection.Name)]
public sealed class HeldVolumeTests
{
    private const ulong Long = 20_000_000_000;
    private const ulong Short = 1_000_000;

    private readonly FileSystemHarness _files = new();
    private readonly GatedTree _tree = new();
    private readonly MountedVolume _volume;

    public HeldVolumeTests() => _volume = _files.Mount(_tree, "Volumes", "one");

    [Fact]
    public void ItIsFlushedAndNobodyGetsInUntilItGoesOn()
    {
        Assert.Equal(Status.Ok, _volume.Hold(Long));
        Assert.Equal(1, _tree.Flushes);
        Assert.Equal(Status.WouldBlock, Stat());
        Assert.Equal(Status.WouldBlock, _volume.Hold(Long));
        _volume.Resume();
        Assert.Equal(Status.NotFound, Stat());
        Assert.Equal(Status.Ok, _volume.Hold(Long));
        _volume.Finish(Status.DeviceRemoved);
        Assert.Equal(Status.DeviceRemoved, Stat());
        Assert.Equal(Status.DeviceRemoved, _volume.Hold(Long));
    }

    [Fact]
    public void WhenItCannotBeFlushedItGoesOn()
    {
        _tree.FlushStatus = Status.DeviceError;
        Assert.Equal(Status.DeviceError, _volume.Hold(Long));
        Assert.Equal(Status.NotFound, Stat());
        _tree.FlushStatus = Status.Ok;
        Assert.Equal(Status.Ok, _volume.Hold(Long));
    }

    [Fact]
    public async Task ItWaitsForThoseWhoAreInTheDriver()
    {
        var token = TestContext.Current.CancellationToken;
        _tree.IsClosed = true;
        var call = Task.Run(Stat, token);
        await _tree.Inside.WaitAsync(token);
        Assert.Equal(Status.TimedOut, _volume.Hold(Short));
        Assert.Equal(0, _tree.Flushes);
        // It goes on, for others too.
        var other = Task.Run(Stat, token);
        await _tree.Inside.WaitAsync(token);

        var hold = Task.Run(() => _volume.Hold(Long), token);
        while (Stat("x") != Status.WouldBlock)
            await Task.Delay(1, token);
        Assert.False(hold.IsCompleted);
        Assert.Equal(0, _tree.Flushes);
        _tree.Gate.Release(2);
        Assert.Equal(Status.NotFound, await call);
        Assert.Equal(Status.NotFound, await other);
        Assert.Equal(Status.Ok, await hold);
        Assert.Equal(1, _tree.Flushes);
    }

    [Fact]
    public async Task AVolumeThatGoesMeanwhileIsNotWaitedFor()
    {
        var token = TestContext.Current.CancellationToken;
        _tree.IsClosed = true;
        var call = Task.Run(Stat, token);
        await _tree.Inside.WaitAsync(token);
        var hold = Task.Run(() => _volume.Hold(Long), token);
        while (Stat("x") != Status.WouldBlock)
            await Task.Delay(1, token);
        _volume.Finish(Status.DeviceRemoved);
        Assert.Equal(Status.DeviceRemoved, await hold);
        _tree.Gate.Release();
        Assert.Equal(Status.NotFound, await call);          // what the driver said before it was cut off
        Assert.Equal(0, _tree.Flushes);
    }

    /// <summary>Files that are closed while the volume is held are given up once it goes on.</summary>
    [Fact]
    public void NothingStaysHeldBehindIt()
    {
        var root = _files.Directory(ServiceRoles.Admin);
        Assert.Equal(Status.Ok, root.OpenFile("Volumes/one/file", FileRights.Write, FileCreation.Always, out var file));
        Assert.NotEqual(0, _tree.Held);
        Assert.Equal(Status.Ok, _volume.Hold(Long));
        file.Close();
        Assert.NotEqual(0, _tree.Held);
        _volume.Resume();
        Assert.Equal(0, _tree.Held);
    }

    private Status Stat() => Stat("closed");

    private Status Stat(string name) => _files.Admin.Stat("Volumes/one/" + name, out _, out _, out _, out _);

    /// <summary>A call for "closed" waits at the gate while that is closed.</summary>
    private sealed class GatedTree() : MemoryTree(1_000_000)
    {
        public SemaphoreSlim Inside { get; } = new(0);

        public SemaphoreSlim Gate { get; } = new(0);

        public bool IsClosed { get; set; }

        public Status FlushStatus { get; set; } = Status.Ok;

        public int Flushes { get; private set; }

        public override Status Lookup(ulong directory, string name, out ulong node)
        {
            if (IsClosed && name == "closed")
            {
                Inside.Release();
                Gate.Wait();
            }

            return base.Lookup(directory, name, out node);
        }

        public override Status Flush()
        {
            Flushes++;
            return FlushStatus;
        }
    }
}
