using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The Storage subsystem (#71) on disks that sfdisk partitioned: GPT with blocks of 512 bytes and of 4 KiB, with its first copy damaged,
/// and on a disk that is read-only; MBR with logical partitions; and a filesystem's boot sector without a table. volume-tests
/// (tests/UserPrograms/VolumeTests) finds the volumes, writes to them and has the drivers and Storage itself killed. The test then
/// checks that the files hold what was written, and that nothing else in them has changed.
/// </summary>
public sealed class VolumeTests
{
    private const int Sector = 512;
    private const int DiskBytes = 4 * 1024 * 1024;

    // Where volume-tests writes, in a volume's blocks: with a flush, for the interval, and for Storage's end.
    private const int FlushedAt = 16;
    private const int FlushedBlocks = 20;
    private const int TimedAt = 48;
    private const int LeftAt = 56;
    private const int FewBlocks = 3;

    private static readonly DiskImage[] Disks =
    [
        new("gpt", 512, """
            label: gpt
            start=64, size=3000, type=0FC63DAF-8483-4772-8E79-3D69D8477DE4, uuid=10000000-0000-0000-0000-000000000001, name="first"
            start=3064, size=2000, type=EBD0A0A2-B9E5-4433-87C0-68B6B72699C7, uuid=10000000-0000-0000-0000-000000000002, name="second"
            """, [(64, 3000), (3064, 2000)]),
        new("large", 4096, """
            label: gpt
            start=8, size=500, type=0FC63DAF-8483-4772-8E79-3D69D8477DE4, uuid=20000000-0000-0000-0000-000000000001, name="large blocks"
            """, [(8, 500)]),
        new("damaged", 512, """
            label: gpt
            start=64, size=3000, type=0FC63DAF-8483-4772-8E79-3D69D8477DE4, uuid=30000000-0000-0000-0000-000000000001, name="damaged"
            """, []),       // read-only, or UEFI firmware would repair it before the system starts
        new("protected", 512, """
            label: gpt
            start=64, size=3000, type=0FC63DAF-8483-4772-8E79-3D69D8477DE4, uuid=40000000-0000-0000-0000-000000000001, name="protected"
            """, []),
        new("mbr", 512, """
            label: dos
            label-id: 0x5eed0071
            start=64, size=1000, type=83
            start=1128, size=3000, type=f
            start=1192, size=1000, type=83
            start=2320, size=800, type=c
            """, [(64, 1000), (1192, 1000), (2320, 800)]),
        new("whole", 512, null, [(0, 5000)]),
    ];

    public static TheoryData<string, IommuKind> Machines => Iommu.WithAndWithout;

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task VolumesAreFoundUsedAndKept(string arch, IommuKind iommu)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        // In the build's own directory: a system's temporary one can be in memory.
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.RepositoryRoot, "out", $"test-volumes-{Guid.NewGuid():N}"));
        try
        {
            var before = new Dictionary<string, byte[]>();
            foreach (var disk in Disks)
                before[disk.Name] = await disk.MakeAsync(directory.FullName, cancellation);
            await using var qemu = Qemu.StartTestImage(arch, qemuArguments: [.. CapabilityTests.FourCpus, .. Devices(directory.FullName, iommu).SelectMany(pair => pair.Split('|'))], scenario: "volumes", iommu: iommu);

            // Written 10 s before and never flushed by anyone.
            var hasPassed = await qemu.WaitForLineAsync("user volume-tests: the interval has passed", Qemu.BootTimeout, cancellation);
            Assert.True(hasPassed, $"{arch}: the second part did not get to its interval.\n{qemu.OutputSoFar}");
            foreach (var disk in Disks)
                await CheckAsync(disk, TimedAt, false);

            var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
            Assert.False(result.TimedOut, $"{arch}: the volumes scenario did not finish.\n{result.Transcript}");
            var lines = SerialOutput.Lines(result.StandardOutput);
            foreach (var expected in new[]
            {
                "user storage: holds endpoint\\(receive\\) endpoint\\(send\\) endpoint\\(send\\)",
                "user storage: virtio-blk\\.\\d has a damaged GPT; using the copy at its end",
                "user volume-tests: every volume was found, read and written within its bounds",
                "user volume-tests: volumes went and came back with their disk's driver",
                "user volume-tests: no volume was opened while its disk had no driver",
                "user volume-tests: a restarted Storage found everything again",
                "init exited with status 0",
            })
            {
                Assert.True(SerialOutput.HasLine(lines, expected), $"{arch}: no line '{expected}'.\n{result.Transcript}");
            }

            Iommu.AssertQuiet(arch, iommu, result.StandardOutput, until: "every volume was found, read and written within its bounds");
            Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
            foreach (var disk in Disks)
                await CheckAsync(disk, LeftAt, true);

            async Task CheckAsync(DiskImage disk, int upTo, bool isLast)
            {
                var expected = (byte[])before[disk.Name].Clone();
                foreach (var (first, blocks) in disk.Volumes)
                {
                    disk.Invert(expected, first + FlushedAt, FlushedBlocks);
                    disk.Invert(expected, first + blocks - 1, 1);
                    disk.Invert(expected, first + TimedAt, FewBlocks);
                    if (isLast)
                        disk.Invert(expected, first + LeftAt, FewBlocks);
                }

                var actual = await disk.ReadAsync(directory.FullName, cancellation);
                var at = expected.AsSpan().CommonPrefixLength(actual);
                Assert.True(at == expected.Length, $"{arch}: disk {disk.Name}, checked for writes up to block {upTo}, differs at sector {at / Sector}.\n{qemu.OutputSoFar}");
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static IEnumerable<string> Devices(string directory, IommuKind iommu)
    {
        foreach (var disk in Disks)
            yield return $"-drive|if=none,id=dk{disk.Name},format=raw,file={disk.PathIn(directory)}{(disk.Volumes.Length == 0 ? ",readonly=on" : "")}";
        foreach (var device in new[]
        {
            "virtio-blk-pci,drive=dkgpt,disable-legacy=on",
            "virtio-blk-pci,drive=dkprotected,disable-legacy=on",
            "virtio-blk-pci,drive=dkdamaged,disable-legacy=on",
            "nvme,id=dknvme,serial=dk-nvme",
            "nvme-ns,bus=dknvme,nsid=1,drive=dklarge,logical_block_size=4096,physical_block_size=4096",
            "ahci,id=dkahci",
            "ide-hd,bus=dkahci.0,drive=dkmbr",
            "ide-hd,bus=dkahci.1,drive=dkwhole",
        })
        {
            yield return "-device|" + Iommu.Device(device, iommu);
        }
    }

    /// <param name="Name">Its file's name.</param>
    /// <param name="BlockBytes">The size of its blocks, in which sfdisk counts too.</param>
    /// <param name="Table">What sfdisk is told; null for a filesystem's boot sector instead.</param>
    /// <param name="Volumes">The volumes that volume-tests writes to, by first block and length; none on a read-only disk.</param>
    private sealed record DiskImage(string Name, int BlockBytes, string? Table, (int First, int Blocks)[] Volumes)
    {
        public string PathIn(string directory) => Path.Combine(directory, Name + ".img");

        public Task<byte[]> ReadAsync(string directory, CancellationToken cancellation) => File.ReadAllBytesAsync(PathIn(directory), cancellation);

        // The pattern of volume-tests' Volume, then the table over it.
        public async Task<byte[]> MakeAsync(string directory, CancellationToken cancellation)
        {
            var bytes = new byte[Table is null ? Volumes[0].Blocks * BlockBytes : DiskBytes];
            for (var i = 0; i < bytes.Length; i++)
                bytes[i] = (byte)(i / Sector * 31 + i % Sector * 7);
            if (Table is null)
                BootSector().CopyTo(bytes, 0);
            await File.WriteAllBytesAsync(PathIn(directory), bytes, cancellation);
            if (Table is null)
                return bytes;

            var script = Path.Combine(directory, Name + ".sfdisk");
            await File.WriteAllTextAsync(script, Table + "\n", cancellation);
            var made = await ExternalProcess.RunAsync("bash",
                ["-c", "sfdisk --quiet --wipe always --wipe-partitions never --sector-size \"$1\" \"$2\" < \"$3\"", "sfdisk", BlockBytes.ToString(), PathIn(directory), script],
                directory, TimeSpan.FromSeconds(30), cancellation);
            Assert.True(made.ExitCode == 0, made.Transcript);
            if (Name == "damaged")
            {
                bytes = await ReadAsync(directory, cancellation);
                bytes[Sector + 40] ^= 1;
                await File.WriteAllBytesAsync(PathIn(directory), bytes, cancellation);
            }

            return await ReadAsync(directory, cancellation);
        }

        public void Invert(byte[] bytes, int block, int count)
        {
            foreach (ref var b in bytes.AsSpan(block * BlockBytes, count * BlockBytes))
                b = (byte)~b;
        }

        private static byte[] BootSector()
        {
            var sector = new byte[Sector];
            byte[] start = [0xEB, 0x3C, 0x90, .. "DKTESTS "u8, 0, 2, 1, 1, 0, 2, 0xE0, 0, 0, 0, 0xF8];
            start.CopyTo(sector, 0);
            sector[510] = 0x55;
            sector[511] = 0xAA;
            return sector;
        }
    }
}
