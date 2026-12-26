using System.Text;
using DotKernel.Abi;
using DotKernel.Drivers.Fs.RamFs;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.StorageSubsystem;
using DotKernel.Tests.Analyzers.Block;
using DotKernel.Tests.Analyzers.FileSystem.Fat;
using Xunit;

namespace DotKernel.Tests.Analyzers.FileSystem;

/// <summary>The initrd as a volume (#76), from archives that tar makes, and Storage's disk that is memory.</summary>
[Collection(BlockCollection.Name)]
public sealed class ArchiveVolumeTests : IDisposable
{
    private const ulong Root = IFileSystemDriver.RootNode;

    private readonly FatTools _tools = new();

    public void Dispose() => _tools.Dispose();

    [Theory]
    [InlineData(512)]
    [InlineData(4096)]
    public async Task ItShowsWhatTarPacked(uint blockBytes)
    {
        var files = new Dictionary<string, byte[]?>
        {
            ["/init"] = Content(70_000), ["/empty"] = [], ["/drivers"] = null, ["/drivers/fat32"] = null, ["/drivers/fat32/driver.elf"] = Content(5000),
            ["/drivers/fat32/driver.manifest"] = Content(511), ["/drivers/pci"] = null, ["/drivers/pci/driver.elf"] = Content(512),
        };
        using var model = new ModelVolume(await PackAsync(files), blockBytes) { IsReadOnly = true };
        var volume = ArchiveVolume.Open(model.Open(), out var status);
        Assert.Equal(Status.Ok, status);
        var found = Pair.Everything(volume!);
        Assert.Equal(files.Keys.Order(StringComparer.Ordinal), found.Keys.Order(StringComparer.Ordinal));
        foreach (var (path, bytes) in files)
            Assert.Equal(bytes, found[path]);
        Assert.Equal(Status.Ok, volume!.Lookup(Root, "init", out var node));
        Assert.Equal(Status.NotFound, volume.Lookup(Root, "INIT", out _));
        Assert.Equal(Status.Ok, volume.GetAttributes(node, out _, out var length, out _, out var modified));
        Assert.Equal((70_000ul, 1_600_000_000_000_000_000ul), (length, modified));
        Assert.Equal(Status.MissingRights, Pair.Write(volume, node, 0, new byte[3], 1, out _));
        Assert.Equal(Status.MissingRights, volume.SetLength(node, 0, 1));
        Assert.Equal(Status.MissingRights, volume.Create(Root, "new", false, 1, out _));
        Assert.Equal(Status.MissingRights, volume.Remove(Root, "init"));
        Assert.Equal(Status.MissingRights, volume.Rename(Root, "init", Root, "other"));
        Assert.Equal(Status.InvalidArgument, volume.Lookup(999, "init", out _));
        Assert.Equal(Status.WrongType, volume.Lookup(node, "x", out _));
    }

    [Theory]
    [InlineData("../out")]
    [InlineData("a/../../out")]
    [InlineData("a//b")]
    [InlineData("file/below")]
    public void AnArchiveWithABadPathIsRefused(string path)
    {
        using var model = new ModelVolume([.. Member("file", 3), .. Member(path, 3), .. new byte[1024]]);
        Assert.Null(ArchiveVolume.Open(model.Open(), out var status));
        Assert.Equal(Status.InvalidArgument, status);
    }

    [Fact]
    public async Task ADamagedArchiveIsRefusedOrRead()
    {
        var good = await PackAsync(new() { ["/a"] = Content(3000), ["/b"] = null, ["/b/c"] = Content(900) });
        var random = new Random(1);
        for (var round = 0; round < 3000; round++)
        {
            byte[] bytes = [.. good];
            for (var i = random.Next(1, 5); i > 0; i--)
                bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
            using var model = new ModelVolume(bytes);
            if (ArchiveVolume.Open(model.Open(), out _) is { } volume)
                Pair.Everything(volume);
        }
    }

    [Fact]
    public void MemoryIsADiskThatCannotBeWritten()
    {
        var pages = PageBuffer.Allocate(20, out _);
        var content = Content(20 * 4096);
        pages.Write(0, content);
        var disk = new MemoryDisk(pages);
        Assert.Equal((160ul, 512u, true), (disk.Blocks, disk.BlockBytes, disk.IsReadOnly));
        Assert.Equal(Status.Ok, disk.Read(33, 127));
        var got = new byte[127 * 512];
        Assert.Equal(Status.Ok, disk.Take(0, got));
        Assert.Equal(content.AsSpan(33 * 512, got.Length).ToArray(), got);
        Assert.Equal(Status.InvalidArgument, disk.Read(159, 2));
        Assert.Equal(Status.InvalidArgument, disk.Read(ulong.MaxValue, 1));
        Assert.Equal(Status.InvalidArgument, disk.Read(0, 129));
        Assert.Equal(Status.MissingRights, disk.Write(0, 1));
        disk.Close();
    }

    private static byte[] Content(int length) => [.. Enumerable.Range(0, length).Select(i => (byte)(i * 7 + i / 251))];

    private static byte[] Member(string name, int size)
    {
        var header = new byte[512];
        Encoding.ASCII.GetBytes(name).CopyTo(header, 0);
        Encoding.ASCII.GetBytes(Convert.ToString(size, 8).PadLeft(11, '0')).CopyTo(header, 124);
        Encoding.ASCII.GetBytes("00000000000").CopyTo(header, 136);
        header[156] = (byte)'0';
        Encoding.ASCII.GetBytes("ustar\0" + "00").CopyTo(header, 257);
        header.AsSpan(148, 8).Fill((byte)' ');
        Encoding.ASCII.GetBytes(Convert.ToString(header.Sum(b => b), 8).PadLeft(6, '0') + "\0").CopyTo(header, 148);
        return [.. header, .. new byte[512]];
    }

    private async Task<byte[]> PackAsync(Dictionary<string, byte[]?> files)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_tools.Folder, "packed")).FullName;
        foreach (var (path, bytes) in files)
        {
            if (bytes == null)
                Directory.CreateDirectory(folder + path);
            else
                await File.WriteAllBytesAsync(folder + path, bytes, TestContext.Current.CancellationToken);
        }

        var archive = Path.Combine(_tools.Folder, "packed.tar");
        // The files alone, as the build does it: their directories follow from their names.
        await _tools.RunAsync("bash", ["-c", "cd \"$1\" && find . -type f | sed 's|^\\./||' | tar --format=ustar --mtime=@1600000000 -cf \"$2\" -T -", "tar", folder, archive]);
        return await File.ReadAllBytesAsync(archive, TestContext.Current.CancellationToken);
    }
}
