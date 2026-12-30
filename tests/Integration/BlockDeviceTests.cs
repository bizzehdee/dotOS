using System.Text;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The disk drivers (#70) on QEMU's virtio, NVMe and AHCI devices. The test makes each disk with a pattern of its own, device-tests
/// (StorageChecks) reads it, writes to it and has every driver killed and reloaded, and the test then looks at what is in the files.
/// </summary>
public sealed class BlockDeviceTests
{
    private const int SectorBytes = 512;
    private const int DiskBytes = 4 * 1024 * 1024;
    private const int ChangedSector = 1024;
    private const int ReadOnlyDisk = 2;

    // Each disk's block size and the most bytes its driver moves at once.
    private static readonly (int BlockBytes, int Most)[] Disks = [(512, 131072), (512, 131072), (512, 131072), (4096, 131072), (512, 65536), (512, 65536)];

    public static TheoryData<string, IommuKind> Machines => Iommu.WithAndWithout;

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task EveryKindOfDiskIsReadAndWritten(string arch, IommuKind iommu)
    {
        _ = RepositoryLayout.KernelImage(arch);
        // In the build's own directory: a system's temporary one can be in memory.
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.RepositoryRoot, "out", $"test-disks-{Guid.NewGuid():N}"));
        try
        {
            var files = Enumerable.Range(0, Disks.Length).Select(i => Path.Combine(directory.FullName, $"disk{i + 1}.img")).ToArray();
            for (var i = 0; i < files.Length; i++)
                await File.WriteAllBytesAsync(files[i], Contents(i + 1), TestContext.Current.CancellationToken);
            await using var qemu = Qemu.StartTestImage(arch, qemuArguments: [.. CapabilityTests.FourCpus, .. Devices(files, iommu)], scenario: "storage", iommu: iommu);
            var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);

            Assert.False(result.TimedOut, $"{arch}: the storage scenario did not finish.\n{result.Transcript}");
            var lines = SerialOutput.Lines(result.StandardOutput);
            foreach (var expected in new[]
            {
                "user device-tests: every disk was read and written, and refused what it should",
                "user device-tests: every disk was there again after its driver was killed, and reloaded",
                "init exited with status 0",
            })
            {
                Assert.True(SerialOutput.HasLine(lines, expected), $"{arch}: no line '{expected}'.\n{result.Transcript}");
            }

            Iommu.AssertQuiet(arch, iommu, result.StandardOutput, until: "every disk was read and written, and refused what it should");
            Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
            for (var i = 0; i < files.Length; i++)
            {
                var expected = Contents(i + 1);
                if (i + 1 != ReadOnlyDisk)
                    Change(expected, Disks[i]);
                var actual = await File.ReadAllBytesAsync(files[i], TestContext.Current.CancellationToken);
                Assert.True(expected.AsSpan().SequenceEqual(actual),
                    $"{arch}: disk {i + 1} does not hold what the guest wrote, and only that.\n{result.Transcript}");
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // Two virtio disks, the second read-only; two namespaces of an NVMe controller; two disks on an AHCI controller.
    private static string[] Devices(string[] files, IommuKind iommu)
    {
        List<string> arguments = [];
        for (var i = 0; i < files.Length; i++)
            arguments.AddRange(["-drive", $"if=none,id=dkdisk{i + 1},format=raw,file={files[i]}{(i + 1 == ReadOnlyDisk ? ",readonly=on" : "")}"]);
        foreach (var device in new[]
        {
            "virtio-blk-pci,drive=dkdisk1,disable-legacy=on",
            "virtio-blk-pci,drive=dkdisk2,disable-legacy=on",
            "nvme,id=dknvme,serial=dk-nvme",
            "nvme-ns,bus=dknvme,nsid=1,drive=dkdisk3",
            "nvme-ns,bus=dknvme,nsid=2,drive=dkdisk4,logical_block_size=4096,physical_block_size=4096",
            "ahci,id=dkahci",
            "ide-hd,bus=dkahci.0,drive=dkdisk5",
            "ide-hd,bus=dkahci.3,drive=dkdisk6",
        })
        {
            arguments.AddRange(["-device", Iommu.Device(device, iommu)]);
        }

        return [.. arguments];
    }

    // The first sector names the disk; the rest is what StorageChecks expects.
    private static byte[] Contents(int disk)
    {
        var bytes = new byte[DiskBytes];
        for (var i = SectorBytes; i < bytes.Length; i++)
            bytes[i] = (byte)(i / SectorBytes * 31 + i % SectorBytes * 7 + disk);
        Encoding.ASCII.GetBytes("DKDISK").CopyTo(bytes, 0);
        bytes[6] = (byte)disk;
        return bytes;
    }

    private static void Change(byte[] bytes, (int BlockBytes, int Most) disk)
    {
        Invert(bytes.AsSpan(ChangedSector * SectorBytes, 2 * disk.Most));
        Invert(bytes.AsSpan(bytes.Length - disk.BlockBytes));
    }

    private static void Invert(Span<byte> bytes)
    {
        foreach (ref var b in bytes)
            b = (byte)~b;
    }
}
