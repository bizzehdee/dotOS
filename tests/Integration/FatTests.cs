using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The FAT32 and initrd drivers (#76) in the guest, on one volume behind virtio-blk and one behind nvme. mkfs.fat makes them and mtools puts
/// files on them; file-tests (tests/UserPrograms/FileTests, Fat) reads and changes them and has a driver killed. Then fsck.fat must find
/// nothing wrong, and mtools every byte.
/// </summary>
public sealed class FatTests
{
    private const int Many = 120;

    // The volume's label, its cluster size in sectors, and how many bytes the disk's blocks have.
    private static readonly (string Label, int PerCluster, string Device)[] Disks =
    [
        ("FIRST", 1, "virtio-blk-pci,drive=dkFIRST,disable-legacy=on"),
        ("SECOND", 8, "nvme,serial=dk-second,drive=dkSECOND"),
    ];

    private static readonly Dictionary<string, int> FromLinux = new()
    {
        ["README.TXT"] = 1234, ["a long name with an \u00fc in it.bin"] = 200_000, ["removed.bin"] = 5000, ["renamed.bin"] = 77_777,
    };

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task LinuxAndDotKernelReadEachOthersFiles(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        // In the build's own directory: a system's temporary one can be in memory.
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.RepositoryRoot, "out", $"test-fat-guest-{Guid.NewGuid():N}")).FullName;
        try
        {
            var source = Directory.CreateDirectory(Path.Combine(directory, "From Linux")).FullName;
            foreach (var (name, length) in FromLinux)
                await File.WriteAllBytesAsync(Path.Combine(source, name), FatImage.Pattern(length), cancellation);
            foreach (var (label, perCluster, _) in Disks)
            {
                await FatImage.MakeAsync(ImageOf(label), label, perCluster, cancellation);
                await FatImage.RunAsync(directory, cancellation, "mcopy", "-s", "-i", $"{ImageOf(label)}@@{FatImage.FirstSector * FatImage.Sector}", source, "::/");
            }

            await using var qemu = Qemu.StartTestImage(arch, qemuArguments:
            [
                .. CapabilityTests.FourCpus,
                .. Disks.SelectMany(disk => new[] { "-drive", $"if=none,id=dk{disk.Label},format=raw,file={ImageOf(disk.Label)}", "-device", disk.Device }),
            ], scenario: "fat");
            var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
            Assert.False(result.TimedOut, $"{arch}: the fat scenario did not finish.\n{result.Transcript}");
            var lines = SerialOutput.Lines(result.StandardOutput);
            ulong hash = 14695981039346656037;
            var init = await File.ReadAllBytesAsync(Path.Combine(RepositoryLayout.OutDirectory, arch, "user", "init"), cancellation);
            foreach (var b in init)
                hash = (hash ^ b) * 1099511628211;
            foreach (var expected in new[]
            {
                "user storage: initrd\\.p0: \\d+ blocks at 0, read-only",
                "user filesystem: initrd\\.p0 is mounted at /Volumes/initrd\\.p0, ustar, read-only",
                $"user file-tests: fat: init has {init.Length} bytes and hash {hash}",
                "user file-tests: fat: everything was as it should be",
                "init exited with status 0",
            })
            {
                Assert.True(SerialOutput.HasLine(lines, expected), $"{arch}: no line '{expected}'.\n{result.Transcript}");
            }

            Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
            foreach (var (label, _, _) in Disks)
                await CheckAsync(label, result.Transcript);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        string ImageOf(string label) => Path.Combine(directory, label + ".img");

        async Task CheckAsync(string label, string transcript)
        {
            var into = await FatImage.ReadAsync(ImageOf(label), isClean: true, $"{arch}, {label}:\n{transcript}", cancellation);

            var expected = new Dictionary<string, int>
            {
                ["From Linux/README.TXT"] = 1234, ["From Linux/a long name with an \u00fc in it.bin"] = 200_000,
                ["From DotKernel/was renamed.bin"] = 77_777, ["From DotKernel/a big one.bin"] = 700_000, ["From DotKernel/written last.bin"] = 70_000,
            };
            for (var i = 1; i < Many; i += 2)
                expected[$"From DotKernel/many/one of many with number {i}.txt"] = i * 97 + 1;
            var found = Directory.GetFiles(into, "*", SearchOption.AllDirectories).Select(path => path[(into.Length + 1)..]);
            Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
            foreach (var (path, length) in expected)
                Assert.Equal(FatImage.Pattern(length), await File.ReadAllBytesAsync(Path.Combine(into, path), cancellation));
        }
    }
}
