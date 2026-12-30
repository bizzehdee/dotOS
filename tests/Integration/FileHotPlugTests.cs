using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// A disk with a FAT32 volume that comes and goes while its files are in use (#72), behind a PCIe root port. file-tests (HotPlug) writes and
/// ejects, and says when this is to plug it in or pull it out. After each ejection fsck.fat finds nothing wrong, and every byte is there,
/// although nobody flushed.
/// </summary>
public sealed class FileHotPlugTests
{
    private const int Slot = 0x10;
    private const int Files = 12;
    private const string Disk = "plugged";

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task FilesAreWholeWheneverTheDiskLeavesInOrder(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        // In the build's own directory: a system's temporary one can be in memory.
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.RepositoryRoot, "out", $"test-file-hot-plug-{Guid.NewGuid():N}")).FullName;
        try
        {
            var image = Path.Combine(directory, Disk + ".img");
            await FatImage.MakeAsync(image, "PLUGGED", 8, cancellation);
            var root = await FatImage.RootSectorAsync(image, cancellation);
            var socket = Qmp.NewSocketPath();
            var memorySocket = Qmp.NewSocketPath();
            // q35 leaves its slots to the firmware's methods unless it is told not to.
            string[] owner = arch == "x64" ? ["-global", "ICH9-LPC.acpi-pci-hotplug-with-bridge-support=off"] : [];
            await using var qemu = Qemu.StartTestImage(arch, qemuArguments:
            [
                .. CapabilityTests.FourCpus, .. owner, .. Qmp.Arguments(socket), .. PhysicalMemory.Arguments(memorySocket),
                "-device", $"pcie-root-port,id=slot-plugged,chassis=1,slot=1,addr=0x{Slot:x}",
            ], scenario: "file-hot-plug");
            await using var qmp = await Qmp.ConnectAsync(socket, Qemu.BootTimeout, cancellation);
            var expected = new Dictionary<string, int> { ["kept/open.bin"] = 90_000 };
            for (var i = 0; i < Files; i++)
                expected[$"kept/file {i}.bin"] = i * 5000 + 1;

            await PlugInAsync(1);
            await SeeAsync("user file-tests: it was ejected");
            await CheckAsync(isClean: true);

            await PlugInAsync(2, failsOnceAt: root);
            await SeeAsync("user file-tests: it stayed once, and then it was ejected");
            expected["refused.bin"] = 7000;
            await CheckAsync(isClean: true);

            await PlugInAsync(3);
            await SeeAsync("user file-tests: pull it out now");
            await Task.Delay(700, cancellation);            // with writes under way
            await PcieSlot.PullOutAsync(qmp, memorySocket, Slot, cancellation);
            await SeeAsync("user file-tests: it was pulled out");

            await PlugInAsync(4);
            await SeeAsync("user file-tests: it came back and was ejected");
            expected["last.bin"] = 20_000;
            // What was being written may have left something behind that belongs to no file.
            await CheckAsync(isClean: false);

            var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
            Assert.False(result.TimedOut, $"{arch}: the scenario did not finish.\n{result.Transcript}");
            var lines = SerialOutput.Lines(result.StandardOutput);
            foreach (var line in new[] { "user filesystem: /Volumes/.* was unmounted", "user filesystem: /Volumes/.* stays, as it could not be written out: .*", "init exited with status 0" })
                Assert.True(SerialOutput.HasLine(lines, line), $"{arch}: no line '{line}'.\n{result.Transcript}");
            Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");

            async Task SeeAsync(string line, int count = 1) =>
                Assert.True(await qemu.WaitForLinesAsync(line, count, Qemu.BootTimeout, cancellation), $"{arch}: not {count} lines of '{line}'.\n{qemu.OutputSoFar}");

            async Task PlugInAsync(int count, int? failsOnceAt = null)
            {
                await SeeAsync("user file-tests: plug it in now", count);
                await GoneAsync();
                await qmp.PlugInDiskAsync("virtio-blk-pci", Disk, "slot-plugged", image, failsOnceAt, iommu: IommuKind.None, cancellation);
            }

            // The system says that it is done with a disk a moment before the slot loses its power, which is when QEMU takes it out.
            async Task GoneAsync()
            {
                for (var end = DateTime.UtcNow + TimeSpan.FromSeconds(20); await qmp.HasDeviceAsync(Disk, cancellation); await Task.Delay(20, cancellation))
                    Assert.True(DateTime.UtcNow < end, $"{arch}: the disk was not let out of its slot.\n{qemu.OutputSoFar}");
            }

            async Task CheckAsync(bool isClean)
            {
                await GoneAsync();
                var files = await FatImage.ReadAsync(image, isClean, $"{arch}:\n{qemu.OutputSoFar}", cancellation);
                var found = Directory.GetFiles(files, "*", SearchOption.AllDirectories).Select(path => path[(files.Length + 1)..]).Where(path => !path.StartsWith("lost ", StringComparison.Ordinal));
                Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
                foreach (var (path, length) in expected)
                    Assert.Equal(FatImage.Pattern(length), await File.ReadAllBytesAsync(Path.Combine(files, path), cancellation));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
