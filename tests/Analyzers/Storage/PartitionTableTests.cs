using System.Buffers.Binary;
using DotKernel.Abi;
using DotKernel.StorageSubsystem;
using Xunit;

namespace DotKernel.Tests.Analyzers.Storage;

/// <summary>
/// Partition tables (#71). The disks in Fixtures were made by sgdisk (gpt), sfdisk (mbr) and mformat (fat), not by this project.
/// </summary>
public sealed class PartitionTableTests
{
    private const int Sector = 512;
    private const int EntriesAt = 2 * Sector;

    [Fact]
    public void AGptIsRead()
    {
        var volumes = Read(ModelDisk.Fixture("gpt"), PartitionScheme.Gpt);
        Assert.Equal(2, volumes.Count);
        Check(volumes[0], 1, 40, 1000, "C12A7328-F81F-11D2-BA4B-00A0C93EC93B", "AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE", "EFI System", false);
        Check(volumes[1], 3, 1040, 1008, "EBD0A0A2-B9E5-4433-87C0-68B6B72699C7", "01234567-89AB-CDEF-0123-456789ABCDEF", "Data é", true);
    }

    [Fact]
    public void AnMbrWithLogicalPartitionsIsRead()
    {
        var volumes = Read(ModelDisk.Fixture("mbr"), PartitionScheme.Mbr);
        Assert.Equal(3, volumes.Count);
        Check(volumes[0], 1, 8, 1000, "0C", "1234ABCD-01", "", false);
        Check(volumes[1], 5, 1016, 500, "83", "1234ABCD-05", "", false);
        Check(volumes[2], 6, 1600, 600, "0B", "1234ABCD-06", "", false);
    }

    [Fact]
    public void AFilesystemWithoutATableIsOneVolume()
    {
        var volume = Assert.Single(Read(ModelDisk.Fixture("fat"), PartitionScheme.WholeDisk));
        Check(volume, 0, 0, 2880, "", "", "", false);
    }

    [Fact]
    public void AnEmptyDiskHasNone() => Assert.Empty(Read(new ModelDisk(64), PartitionScheme.None));

    /// <summary>One bit anywhere in the first copy, and the second is used; both, and nothing is.</summary>
    [Theory]
    [InlineData(Sector + 3)]
    [InlineData(Sector + 60)]
    [InlineData(Sector + 72)]
    [InlineData(EntriesAt + 32)]
    [InlineData(EntriesAt + 127 * 128)]
    public void ADamagedGptIsReadFromItsCopy(int at)
    {
        var disk = ModelDisk.Fixture("gpt");
        disk.Current[at] ^= 1;
        Assert.Equal([40UL, 1040UL], Read(disk, PartitionScheme.GptBackup).Select(v => v.FirstBlock));
        disk.Current[^(Sector - 60)] ^= 1;
        Assert.Empty(Read(disk, PartitionScheme.Damaged));
        Assert.Empty(disk.Writes);
    }

    [Fact]
    public void AGptThatCannotBeReadIsReadFromItsCopy()
    {
        var disk = ModelDisk.Fixture("gpt");
        disk.BadBlocks.Add(1);
        Assert.Equal(2, Read(disk, PartitionScheme.GptBackup).Count);
    }

    /// <summary>Tables with good checksums that say what cannot be; <paramref name="at"/> counts from the header or the entries.</summary>
    [Theory]
    [InlineData(true, 80, 0xFFFF_FFFFUL)]                       // the number of entries
    [InlineData(true, 80, 0UL)]
    [InlineData(true, 84, 1UL)]                                 // their size
    [InlineData(true, 84, 0x8000_0000UL)]
    [InlineData(true, 72, 0UL)]                                 // their place
    [InlineData(true, 72, 100UL)]
    [InlineData(true, 72, ulong.MaxValue)]
    [InlineData(true, 40, 1UL)]                                 // the first block for volumes
    [InlineData(true, 48, ulong.MaxValue)]                      // the last
    [InlineData(true, 24, 5UL)]                                 // the header's own
    [InlineData(false, 32, 0UL)]                                // a volume's first block
    [InlineData(false, 40, ulong.MaxValue)]                     // its last
    [InlineData(false, 40, 39UL)]
    [InlineData(false, 40, 1040UL)]                             // one shared with the next volume
    public void AGptThatContradictsItselfIsRefused(bool inHeader, int at, ulong value)
    {
        var disk = ModelDisk.Fixture("gpt");
        var is32 = inHeader && at is 80 or 84;
        var field = disk.Current.AsSpan((inHeader ? Sector : EntriesAt) + at);
        if (is32)
            BinaryPrimitives.WriteUInt32LittleEndian(field, (uint)value);
        else
            BinaryPrimitives.WriteUInt64LittleEndian(field, value);
        disk.Current[^Sector] ^= 1;                             // no second copy
        Seal(disk.Current);
        Assert.Empty(Read(disk, PartitionScheme.Damaged));
    }

    [Fact]
    public void ALabelCannotSteerATerminal()
    {
        var disk = ModelDisk.Fixture("gpt");
        "\x1b[2J"u8.ToArray().Select((b, i) => (b, i)).ToList().ForEach(c => disk.Current[EntriesAt + 56 + 2 * c.i] = c.b);
        Seal(disk.Current);
        Assert.Equal("?[2Jystem"[..4], Read(disk, PartitionScheme.Gpt)[0].Label[..4]);
    }

    [Theory]
    [InlineData(446, 0x12)]                                     // neither active nor inactive
    [InlineData(454, 0)]                                        // the table's own block
    [InlineData(461, 0x7F)]                                     // past the disk's end
    [InlineData(459, 0x04)]                                     // into the extended partition
    [InlineData(1008 * Sector + 510, 0)]                        // a link without its signature
    [InlineData(1008 * Sector + 462 + 8, 0)]                    // a link to itself
    [InlineData(1008 * Sector + 462 + 9, 0x40)]                 // a link out of the extended partition
    [InlineData(1008 * Sector + 446 + 13, 0x40)]                // a volume out of it
    public void AnMbrThatContradictsItselfIsRefused(int at, byte value)
    {
        var disk = ModelDisk.Fixture("mbr");
        Assert.NotEqual(value, disk.Current[at]);
        disk.Current[at] = value;
        if (at == 1008 * Sector + 462 + 8)
            disk.Current[at + 1] = 0;
        Assert.Empty(Read(disk, PartitionScheme.Damaged));
    }

    /// <summary>Whatever is on a disk, reading its table ends, and no volume leaves the disk or overlaps another.</summary>
    [Theory]
    [InlineData("gpt")]
    [InlineData("mbr")]
    [InlineData("fat")]
    public void DamageNeverGivesAVolumeThatCannotBe(string name)
    {
        var random = new Random(71);
        var whole = ModelDisk.Fixture(name).Medium;
        int[] places = name == "mbr" ? [0, 1008 * Sector, 1592 * Sector] : [0, Sector, EntriesAt, whole.Length - Sector];
        for (var run = 0; run < 3000; run++)
        {
            var bytes = whole[..(random.Next(4) == 0 ? random.Next(1, whole.Length / Sector) * Sector : whole.Length)];
            for (var i = random.Next(1, 12); i > 0; i--)
            {
                var at = places[random.Next(places.Length)] + (name == "mbr" || random.Next(3) == 0 ? 440 + random.Next(72) : random.Next(Sector));
                if (at < bytes.Length)
                    bytes[at] = random.Next(2) == 0 ? (byte)random.Next(256) : (byte)(random.Next(4) * 0x55);
            }

            if (name == "gpt" && bytes.Length > 34 * Sector)
                Seal(bytes);
            var disk = new ModelDisk(bytes);
            var volumes = new List<Volume>();
            Assert.Equal(Status.Ok, PartitionTable.Read(disk, volumes, out _));
            Assert.InRange(disk.Reads.Count, 1, 200);
            ulong end = 0;
            foreach (var volume in volumes.OrderBy(v => v.FirstBlock))
            {
                Assert.True(volume.Blocks > 0 && volume.FirstBlock >= end && volume.Blocks <= disk.Blocks - volume.FirstBlock);
                end = volume.FirstBlock + volume.Blocks;
            }
        }
    }

    // Makes the first copy's checksums right again. Where the entries' own is of bytes that are not there, it stays.
    private static void Seal(byte[] disk)
    {
        var header = disk.AsSpan(Sector, Sector);
        BinaryPrimitives.WriteUInt32LittleEndian(header[88..], Crc32.Of(disk, EntriesAt, 128 * 128));
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..], Crc32.Of(disk, Sector, 92));
    }

    private static List<Volume> Read(ModelDisk disk, PartitionScheme expected)
    {
        var volumes = new List<Volume>();
        Assert.Equal(Status.Ok, PartitionTable.Read(disk, volumes, out var scheme));
        Assert.Equal(expected, scheme);
        return volumes;
    }

    private static void Check(Volume volume, int number, ulong first, ulong blocks, string type, string id, string label, bool isReadOnly) =>
        Assert.Equal((number, first, blocks, type, id, label, isReadOnly),
            (volume.Number, volume.FirstBlock, volume.Blocks, volume.Type, volume.Id, volume.Label, volume.IsReadOnly));
}
