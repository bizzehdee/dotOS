using System.Text.RegularExpressions;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The system volume (#77): a copy of the disk image, which keeps what is written, is booted twice beside a disk that also has an EFI
/// partition. file-tests (tests/UserPrograms/FileTests, SystemVolume) checks what is where, and data-app (#74) keeps a file in its own directory; then fsck.fat and mtools look at both.
/// </summary>
public sealed class SystemVolumeTests
{
    private const int Sector = 512;
    private const int FirstSector = 2048;           // of the partition on both disks (build/lib/image.sh)
    private const int SystemSectors = 126976;
    private const int DecoySectors = 40960;
    private const string Text = "written in the first boot";

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheVolumeItBootedFromIsTheTop(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        // In the build's own directory: a system's temporary one can be in memory.
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-system-{Guid.NewGuid():N}")).FullName;
        try
        {
            var system = Path.Combine(directory, "system.img");
            var decoy = Path.Combine(directory, "decoy.img");
            File.Copy(RepositoryLayout.ScenarioDiskImage("system"), system);
            await using (var file = File.Create(decoy))
                file.SetLength((FirstSector + DecoySectors + 2048) * Sector);
            await RunAsync("bash", "-c", $"printf 'label: gpt\\nstart={FirstSector}, size={DecoySectors}, type=uefi\\n' | sfdisk --quiet \"$1\"", "sfdisk", decoy);
            await RunAsync("mkfs.fat", "-F", "32", "-n", "DECOY", "-s", "1", "--offset", $"{FirstSector}", decoy, $"{DecoySectors / 2}");

            var transcripts = string.Empty;
            foreach (var boot in new[] { "first", "same or a later" })
            {
                await using var qemu = Qemu.StartTestImage(arch, image: system, qemuArguments:
                    [.. CapabilityTests.FourCpus, "-drive", $"if=none,id=dkdecoy,format=raw,file={decoy}", "-device", "virtio-blk-pci,drive=dkdecoy,disable-legacy=on"]);
                var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
                transcripts += result.Transcript;
                Assert.False(result.TimedOut, $"{arch}: the system scenario did not finish.\n{result.Transcript}");
                var lines = SerialOutput.Lines(result.StandardOutput);
                var before = boot == "first" ? 0 : 5;
                foreach (var expected in (string[])
                [
                    .. Enumerable.Range(before + 1, 5).Select(run => $"user data-app: run {run}: kept its file and stayed in its directory"),
                    "user filesystem: \\S+\\.p1 is mounted at /, fat32 'DOTKERNEL'",
                    $"user file-tests: system 1: everything was as it should be in the {boot} boot",
                    "user file-tests: system 2: everything was as it should be in the same or a later boot",
                    "user file-tests: system 3: everything was as it should be in the same or a later boot",
                    "user file-tests: system 4: everything was as it should be in the same or a later boot",
                    "init exited with status 0",
                ])
                {
                    Assert.True(SerialOutput.HasLine(lines, expected), $"{arch}: no line '{expected}'.\n{result.Transcript}");
                }

                Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
            }

            await CheckAsync(system, SystemSectors, transcripts, "/Home/kept between boots.txt", "/Data/last.txt");
            var runs = Path.Combine(directory, "runs.txt");
            await RunAsync("mcopy", "-i", system + ".fat", "::/Data/data-app/runs.txt", runs);
            Assert.Equal("xxxxxxxxxx", await File.ReadAllTextAsync(runs, cancellation));
            await CheckAsync(decoy, DecoySectors, transcripts, "/data.txt");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        async Task RunAsync(string program, params string[] arguments)
        {
            var result = await ExternalProcess.RunAsync(program, arguments, directory, TimeSpan.FromSeconds(60), cancellation);
            Assert.True(result.ExitCode == 0, $"{program} {string.Join(' ', arguments)}: {result.Transcript}");
        }

        async Task CheckAsync(string image, long sectors, string transcripts, params string[] files)
        {
            var volume = image + ".fat";
            await using (var disk = File.OpenRead(image))
            await using (var copy = File.Create(volume))
            {
                disk.Position = FirstSector * Sector;
                await disk.CopyToAsync(copy, cancellation);
                copy.SetLength(sectors * Sector);
            }

            var check = await ExternalProcess.RunAsync("fsck.fat", ["-n", volume], directory, TimeSpan.FromSeconds(60), cancellation);
            Assert.True(check.ExitCode == 0 && !Regex.IsMatch(check.StandardOutput, "Dirty|wrong|unused"), $"{arch}, {image}: {check.Transcript}\n{transcripts}");
            foreach (var file in files)
            {
                var into = Path.Combine(directory, "read back");
                await RunAsync("mcopy", "-n", "-i", volume, "::" + file, into);
                Assert.Equal(Text, await File.ReadAllTextAsync(into, cancellation));
            }
        }
    }
}
