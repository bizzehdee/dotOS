using System.Text;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The FileSystem subsystem (#75) with a filesystem driver of the tests' own (tests/UserPrograms/TestFileSystem), which takes one partition on
/// a virtio-blk disk and one on an NVMe drive behind a PCIe root port. file-tests (tests/UserPrograms/FileTests) uses the files on them, has
/// drivers, FileSystem, Storage and Device killed, and says when this is to pull the drive out and plug it in again.
/// </summary>
public sealed class FileSystemTests
{
    private const int DiskBytes = 4 * 1024 * 1024;
    private const int Slot = 0x10;
    private static readonly string[] Names = ["virtio", "nvme"];

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task FilesAreUsedAndKept(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        // In the build's own directory: a system's temporary one can be in memory.
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.RepositoryRoot, "out", $"test-files-{Guid.NewGuid():N}"));
        try
        {
            foreach (var name in Names)
                await MakeAsync(directory.FullName, name, cancellation);
            var socket = Qmp.NewSocketPath();
            var memorySocket = Qmp.NewSocketPath();
            // q35 leaves its slots to the firmware's methods unless it is told not to.
            string[] owner = arch == "x64" ? ["-global", "ICH9-LPC.acpi-pci-hotplug-with-bridge-support=off"] : [];
            await using var qemu = Qemu.StartTestImage(arch, qemuArguments:
            [
                .. CapabilityTests.FourCpus, .. owner, .. Qmp.Arguments(socket), .. PhysicalMemory.Arguments(memorySocket),
                "-blockdev", $"driver=raw,node-name=dkvirtio,file.driver=file,file.filename={PathOf(directory.FullName, "virtio")}",
                "-device", "virtio-blk-pci,drive=dkvirtio,disable-legacy=on",
                "-device", $"pcie-root-port,id=slot-nvme,chassis=1,slot=1,addr=0x{Slot:x}",
                "-blockdev", $"driver=raw,node-name=dknvme,file.driver=file,file.filename={PathOf(directory.FullName, "nvme")}",
                "-device", "nvme,id=nvme,serial=dk-nvme,bus=slot-nvme,drive=dknvme",
            ], scenario: "files");
            await using var qmp = await Qmp.ConnectAsync(socket, Qemu.BootTimeout, cancellation);

            await SeeAsync("pull the disk out now");
            await PcieSlot.PullOutAsync(qmp, memorySocket, Slot, cancellation);
            await SeeAsync("plug the disk in now");
            for (var end = DateTime.UtcNow + TimeSpan.FromSeconds(20); await qmp.HasDeviceAsync("nvme", cancellation); await Task.Delay(20, cancellation))
                Assert.True(DateTime.UtcNow < end, $"{arch}: the drive did not leave its slot.\n{qemu.OutputSoFar}");
            await qmp.PlugInDiskAsync("nvme", "nvme", "slot-nvme", PathOf(directory.FullName, "nvme"), null, IommuKind.None, cancellation);

            var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
            Assert.False(result.TimedOut, $"{arch}: the files scenario did not finish.\n{result.Transcript}");
            var lines = SerialOutput.Lines(result.StandardOutput);
            foreach (var expected in new[]
            {
                "user filesystem: holds endpoint\\(receive,send,duplicate,transfer\\) endpoint\\(send\\) endpoint\\(send\\) endpoint\\(send\\)",
                "user file-tests: files: everything was as it should be",
                "user file-tests: after-filesystem: everything was as it should be",
                "user file-tests: after-storage: everything was as it should be",
                "user file-tests: after-device: everything was as it should be",
                "user init: filesystem exited with status 0",
                "init exited with status 0",
            })
            {
                Assert.True(SerialOutput.HasLine(lines, expected), $"{arch}: no line '{expected}'.\n{result.Transcript}");
            }

            Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
            // Never flushed by anyone but FileSystem's own end.
            foreach (var name in Names)
            {
                var bytes = await File.ReadAllBytesAsync(PathOf(directory.FullName, name), cancellation);
                Assert.True(bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes("left until the end on a volume")) >= 0, $"{arch}: {name} lacks what was written last.\n{result.Transcript}");
            }

            async Task SeeAsync(string text) =>
                Assert.True(await qemu.WaitForLineAsync("user file-tests: " + text, Qemu.BootTimeout, cancellation), $"{arch}: no line '{text}'.\n{qemu.OutputSoFar}");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string PathOf(string directory, string name) => Path.Combine(directory, name + ".img");

    // With the partition type that test-fs takes.
    private static async Task MakeAsync(string directory, string name, CancellationToken cancellation)
    {
        await using (var file = File.Create(PathOf(directory, name)))
            file.SetLength(DiskBytes);
        var script = Path.Combine(directory, name + ".sfdisk");
        await File.WriteAllTextAsync(script, "label: gpt\nstart=64, size=3000, type=75000000-0000-4000-8000-646B74657374\n", cancellation);
        var made = await ExternalProcess.RunAsync("bash", ["-c", "sfdisk --quiet \"$1\" < \"$2\"", "sfdisk", PathOf(directory, name), script], directory, TimeSpan.FromSeconds(30), cancellation);
        Assert.True(made.ExitCode == 0, made.Transcript);
    }
}
