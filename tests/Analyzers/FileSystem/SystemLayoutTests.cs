using DotKernel.Abi;
using DotKernel.FileSystemSubsystem;
using DotKernel.Interfaces;
using DotKernel.Tests.Analyzers.Block;
using DotKernel.Tests.TestFileSystem;
using DotKernel.User.Runtime;
using Xunit;

namespace DotKernel.Tests.Analyzers.FileSystem;

/// <summary>The system volume's directories (#77), on a volume in memory.</summary>
[Collection(BlockCollection.Name)]
public sealed class SystemLayoutTests
{
    private static readonly string[] Directories = ["System", "System/Logs", "System/Config", "Apps", "Data", "Home"];
    private readonly FileSystemHarness _files = new();
    private readonly CountingTree _tree = new(1000);

    [Fact]
    public void MissingDirectoriesAreMadeAndFlushedOnce()
    {
        var kept = _tree.Add(_tree.Root, "Data", true, [], 7, 7);
        _tree.Add(kept, "mine", false, [1, 2, 3], 7, 7);
        var volume = _files.Mount(_tree);
        Assert.Equal(Status.Ok, SystemLayout.Make(volume, _files.Time));
        var root = _files.Directory(ServiceRoles.Admin);
        foreach (var name in Directories)
        {
            Assert.Equal(Status.Ok, root.Stat(name, out var entry));
            Assert.True(entry.IsDirectory);
            Assert.Equal(name == "Data" ? 7 : _files.Time, entry.Created);
        }

        Assert.Equal(Status.Ok, root.Stat("Data/mine", out var mine));
        Assert.Equal(3UL, mine.Length);
        Assert.Equal((1, 0), (_tree.Flushes, _tree.Held));

        // With nothing to do nothing is written.
        Assert.Equal(Status.Ok, SystemLayout.Make(volume, _files.Time));
        Assert.Equal((1, 0), (_tree.Flushes, _tree.Held));
    }

    [Fact]
    public void AFileInTheWayStaysAndTheOthersAreMade()
    {
        _tree.Add(_tree.Root, "System", false, [1], 0, 0);
        var volume = _files.Mount(_tree);
        Assert.Equal(Status.WrongType, SystemLayout.Make(volume, 0));
        var root = _files.Directory(ServiceRoles.Admin);
        Assert.Equal(Status.Ok, root.Stat("System", out var file));
        Assert.False(file.IsDirectory);
        Assert.Equal(Status.Ok, root.Stat("Home", out _));
        Assert.Equal(0, _tree.Held);
    }

    [Fact]
    public void AReadOnlyVolumeIsLeftAlone()
    {
        _tree.IsReadOnly = true;
        var volume = _files.Mount(_tree);
        Assert.Equal(Status.MissingRights, SystemLayout.Make(volume, 0));
        Assert.Equal((1, 0, 0), (_tree.Count, _tree.Flushes, _tree.Held));
    }

    [Fact]
    public void FlushingTheTopFlushesEveryVolume()
    {
        var other = new CountingTree(1000);
        _files.Mount(_tree);
        _files.Mount(other, "Volumes", "one");
        // The admin's own /, and a session to it that was opened, which is on the volume there.
        Assert.Equal(Status.Ok, _files.Admin.Flush());
        Assert.Equal((1, 1), (_tree.Flushes, other.Flushes));
        Assert.Equal(Status.Ok, _files.Directory(ServiceRoles.Admin).OpenDirectory("/", FileRights.Read, out var top));
        Assert.Equal(Status.Ok, top.Flush());
        Assert.Equal((2, 2), (_tree.Flushes, other.Flushes));
        top.Close();
    }

    [Fact]
    public void GuidsAreWrittenAsGptMeansThem()
    {
        // An EFI system partition's type, as it is on a disk.
        byte[] bytes = [0xFF, 0x28, 0x73, 0x2A, 0xC1, 0x1F, 0xF8, 0xD2, 0x11, 0xBA, 0x4B, 0x00, 0xA0, 0xC9, 0x3E, 0xC9, 0x3B];
        Assert.Equal("C12A7328-F81F-11D2-BA4B-00A0C93EC93B", GuidText.Of(bytes, 1));
        Assert.Equal(new Guid(bytes.AsSpan(1)).ToString("D").ToUpperInvariant(), GuidText.Of(bytes, 1));
    }

    private sealed class CountingTree(ulong capacity) : MemoryTree(capacity)
    {
        public int Flushes { get; private set; }

        public override Status Flush()
        {
            Flushes++;
            return base.Flush();
        }
    }
}
