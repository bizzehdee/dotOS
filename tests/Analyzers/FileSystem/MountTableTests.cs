using System.Buffers.Binary;
using System.Text;
using DotKernel.FileSystemSubsystem;
using DotKernel.Ipc;
using Xunit;

namespace DotKernel.Tests.Analyzers.FileSystem;

/// <summary>Paths, mount points and formats (#75).</summary>
public sealed class MountTableTests
{
    [Theory]
    [InlineData("", "")]
    [InlineData("/", "")]
    [InlineData("//./", "")]
    [InlineData("a", "a")]
    [InlineData("/a/b", "a|b")]
    [InlineData("a//./b/", "a|b")]
    [InlineData("...", "...")]
    [InlineData("..a/b..", "..a|b..")]
    [InlineData("a\\..\\b", "a\\..\\b")]
    public void APathIsTheNamesInIt(string path, string names) => Assert.Equal(names, string.Join('|', FilePath.Split(path)!));

    [Theory]
    [InlineData("..")]
    [InlineData("/..")]
    [InlineData("a/../b")]
    [InlineData("a/..")]
    [InlineData("./..//x")]
    [InlineData("a\0b")]
    [InlineData("a\nb")]
    [InlineData("a\u007f")]
    [InlineData("a\u0085")]
    public void NoPathLeadsUpOrHidesACharacter(string path) => Assert.Null(FilePath.Split(path));

    [Fact]
    public void PathsHaveALimit()
    {
        Assert.Single(FilePath.Split("/" + new string('x', 255))!);
        Assert.Null(FilePath.Split(new string('x', 256)));
        Assert.Null(FilePath.Split(new string('/', 257)));
    }

    [Fact]
    public void AVolumeIsFoundWhereItIsMounted()
    {
        var table = new MountTable();
        Assert.True(table.IsVirtual([]));
        Assert.True(table.IsVirtual(["volumes"]));
        Assert.Null(table.Find(["a"]));
        var disk = Volume(10, "Volumes", "disk.p1");
        Assert.True(table.Add(disk));
        Assert.False(table.Add(Volume(11, "Volumes", "DISK.P1")));
        Assert.Same(disk, table.Find(["Volumes", "disk.p1"]));
        Assert.Same(disk, table.Find(["VOLUMES", "Disk.P1", "a", "b"]));
        Assert.Null(table.Find(["Volumes", "disk.p10"]));
        Assert.Null(table.Find(["Volumes"]));

        var root = Volume(12);
        Assert.True(table.Add(root));
        Assert.False(table.IsVirtual([]));
        Assert.True(table.IsVirtual(["Volumes"]));
        Assert.Same(root, table.Find([]));
        Assert.Same(root, table.Find(["a", "Volumes"]));
        Assert.Same(disk, table.Find(["Volumes", "disk.p1", "a"]));
        // Not something that the volume at / may have there.
        Assert.Null(table.Find(["Volumes", "other"]));

        var data = Volume(13, "Data");
        Assert.True(table.Add(data));
        Assert.Same(data, table.Find(["data", "x"]));
        table.Remove(data);
        Assert.Same(root, table.Find(["data", "x"]));
    }

    [Fact]
    public void VolumesGoNowhereElse()
    {
        var table = new MountTable();
        Assert.False(table.Add(Volume(1, "Volumes")));
        Assert.False(table.Add(Volume(1, "volumes")));
        Assert.False(table.Add(Volume(1, "Data", "x")));
        Assert.False(table.Add(Volume(1, "Volumes", "x", "y")));
        Assert.Empty(table.All());
    }

    [Fact]
    public void AWalkFindsWhatStays()
    {
        var table = new MountTable();
        var volumes = Enumerable.Range(0, 5).Select(i => Volume((ulong)(10 + i), "Volumes", "v" + i)).ToArray();
        foreach (var volume in volumes)
            Assert.True(table.Add(volume));
        Assert.True(table.NextIn([], 0, out var number, out var name));
        Assert.Equal("Volumes", name);
        Assert.False(table.NextIn([], number, out _, out _));

        var seen = new List<string>();
        for (ulong last = 0; table.NextIn(["Volumes"], last, out last, out name);)
        {
            seen.Add(name);
            if (seen.Count == 2)
                table.Remove(volumes[0]);
        }

        Assert.Equal(["v0", "v1", "v2", "v3", "v4"], seen);
        Assert.False(table.NextIn(["Volumes", "v1"], 0, out _, out _));
        Assert.True(table.Hides(["Volumes"], "V1"));
        Assert.True(table.Hides([], "volumes"));
        Assert.False(table.Hides(["Volumes"], "v0"));
    }

    [Fact]
    public void Fat32IsRecognisedByItsBootSector()
    {
        var sector = Fat32();
        Assert.Equal("fs:fat32\n", VolumeFormat.Keys(sector, ""));
        Assert.Equal("fs:fat32\nfs-type:c12a7328-f81f-11d2-ba4b-00a0c93ec93b\n", VolumeFormat.Keys(sector, "C12A7328-F81F-11D2-BA4B-00A0C93EC93B"));
        Assert.Equal("", VolumeFormat.Keys(sector.AsSpan(0, 511), ""));
        Assert.Equal("", VolumeFormat.Keys([], ""));
        Assert.Equal("fs-type:83\n", VolumeFormat.Keys(new byte[512], "83"));
        var archive = new byte[512];
        "ustar\000"u8.CopyTo(archive.AsSpan(257));
        Assert.Equal("fs:ustar\n", VolumeFormat.Keys(archive, ""));
        archive[262] = (byte)' ';
        Assert.Equal("", VolumeFormat.Keys(archive, ""));
        foreach (var at in new[] { 17, 22, 82, 510 })
        {
            var other = Fat32();
            other[at] ^= 0xFF;
            Assert.Equal("", VolumeFormat.Keys(other, ""));
        }
    }

    // As in Microsoft's FAT specification, where it differs from FAT16.
    private static byte[] Fat32()
    {
        var sector = new byte[512];
        BinaryPrimitives.WriteUInt16LittleEndian(sector.AsSpan(11), 512);
        BinaryPrimitives.WriteUInt32LittleEndian(sector.AsSpan(36), 1000);
        Encoding.ASCII.GetBytes("FAT32   ").CopyTo(sector, 82);
        sector[510] = 0x55;
        sector[511] = 0xAA;
        return sector;
    }

    private static MountedVolume Volume(ulong number, params string[] path) => new(number, path, new Endpoint(0xDEAD));
}
