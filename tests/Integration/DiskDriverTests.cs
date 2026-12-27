using System.Text.RegularExpressions;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// Drivers from the disk (#80; DriverPackageTests checks which are there): a driver is installed at the shell, loaded again and
/// killed; what Device refuses never gets there; and files put on the disk from outside are taken when they are signed and passed over when they
/// are not. Without a system volume there is still a shell.
/// </summary>
public sealed class DiskDriverTests
{
    private const string Driver = "virtio-console";
    private const string From = "/Volumes/virtio-blk.[01].p1";
    private const int FirstSector = 2048;
    private const int Sectors = 131072;
    private const int Sector = 512;

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ADriverIsInstalledAndLoadedAgainWithoutARestart(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-drivers-{Guid.NewGuid():N}")).FullName;
        try
        {
            var system = Path.Combine(directory, "system.img");
            var other = Path.Combine(directory, "other.img");
            File.Copy(RepositoryLayout.ScenarioDiskImage("shell"), system);
            await using (var file = File.Create(other))
                file.SetLength((long)(FirstSector + Sectors + 2048) * Sector);
            await RunAsync("bash", "-c", $"printf 'label: gpt\\nstart={FirstSector}, size={Sectors}, type=linux\\n' | sfdisk --quiet \"$1\"", "sfdisk", other);
            await RunAsync("mkfs.fat", "-F", "32", "-n", "PACKAGES", "-s", "1", "--offset", $"{FirstSector}", other, $"{Sectors / 2}");
            foreach (var package in (string[])["virtio-console-0.0.9", "virtio-console-0.2.0", "virtio-console-0.3.0", "pci-9.0.0", "another-key"])
                await RunAsync("mcopy", "-i", $"{other}@@{(long)FirstSector * Sector}", Path.Combine(RepositoryLayout.OutDirectory, "app-packages", package + ".dkpkg"), "::/");

            await using (var qemu = Start())
            {
                var shell = new TypedShell(qemu, arch);
                await shell.SeeAsync("user init: the system is up");
                await shell.SeeAsync($"user device: indexed {Driver} 0.1.0 from the disk");
                await shell.SeeAsync($"user device: started {Driver} 0.1.0");
                await shell.SeeAsync("user device: the drivers on the disk are known");
                await shell.SeeAsync($"user filesystem: \\S+ is mounted at {From}, fat32 'PACKAGES'");
                var at = Regex.Match(qemu.OutputSoFar, $"mounted at ({From}), fat32 'PACKAGES'").Groups[1].Value;

                await shell.AskAsync($"drv install {at}/virtio-console-0.0.9.dkpkg", "(dk> )?not installed: 0.1.0 is installed .*", 60);
                await shell.AskAsync($"drv install {at}/pci-9.0.0.dkpkg", "(dk> )?not installed: the system brings its own pci .*", 60);
                await shell.AskAsync($"drv install {at}/virtio-console-0.3.0.dkpkg", "(dk> )?not installed: the manifest does not match the record .*", 60);
                await shell.AskAsync($"drv install {at}/another-key.dkpkg", "(dk> )?not installed: it is signed with another key .*", 60);

                await shell.AskAsync($"drv install {at}/virtio-console-0.2.0.dkpkg", $"(dk> )?installed {Driver} 0.2.0", 60);
                await shell.SeeAsync($"user device: indexed {Driver} 0.2.0 from the disk");
                await shell.AskAsync("drv list", $"(dk> )?{Driver} 0.1.0 running, devices: 1");
                Assert.DoesNotContain($"started {Driver} 0.2.0", qemu.OutputSoFar);
                await shell.AskAsync($"drv reload {Driver}", $"user device: started {Driver} 0.2.0", 60);
                await shell.AskAsync("drv list", $"(dk> )?{Driver} 0.2.0 running, devices: 1");
                await shell.AskAsync($"drv kill {Driver}", $"user device: {Driver} ended unexpectedly; restarting it");
                await shell.AskAsync("drv list", $"(dk> )?{Driver} 0.2.0 running, devices: 1");
                await shell.AskAsync("drv reload nothing", "user device: no driver nothing on the disk can be used");
                Assert.DoesNotContain("panic: ", qemu.OutputSoFar);
            }

            // Only the good one was stored, under the number after the first. It was typed again perhaps, and then there are more.
            var volume = $"{system}@@{(long)SystemDisk.FirstSector * Sector}";
            var files = await RunAsync("mdir", "-b", "-i", volume, $"::/System/Drivers/{Driver}/{arch}");
            var numbers = Regex.Matches(files, "/0*([0-9]+)\\.tar").Select(match => int.Parse(match.Groups[1].Value)).Order().ToList();
            Assert.Equal(2, numbers.Count);
            Assert.True(numbers[1] == numbers[0] + 1, files);
            Assert.DoesNotContain("another-key", await RunAsync("mdir", "-b", "-i", volume, "::/System/Drivers"));

            // One from outside: as it was built, so in the first version, and over it one that is broken.
            var built = Path.Combine(RepositoryLayout.OutDirectory, arch, "drivers", Driver + ".tar");
            var broken = Path.Combine(directory, "broken.tar");
            var bytes = await File.ReadAllBytesAsync(built, cancellation);
            bytes[bytes.Length / 2] ^= 1;
            await File.WriteAllBytesAsync(broken, bytes, cancellation);
            await RunAsync("mcopy", "-i", volume, broken, $"::/System/Drivers/{Driver}/{arch}/000900.tar");
            await using (var qemu = Start())
            {
                var shell = new TypedShell(qemu, arch);
                await shell.SeeAsync("user init: the system is up");
                await shell.SeeAsync($"user device: refused {Driver}/{arch}/000900.tar: the ELF does not match the record");
                await shell.SeeAsync($"user device: started {Driver} 0.2.0");
            }

            await RunAsync("mcopy", "-i", volume, built, $"::/System/Drivers/{Driver}/{arch}/000901.tar");
            await using (var qemu = Start())
            {
                var shell = new TypedShell(qemu, arch);
                await shell.SeeAsync("user init: the system is up");
                await shell.SeeAsync($"user device: started {Driver} 0.1.0");
                Assert.DoesNotContain($"started {Driver} 0.2.0", qemu.OutputSoFar);
            }

            ExternalProcess Start() => Qemu.StartTestImage(arch, image: system, interactive: true, qemuArguments:
            [
                "-drive", $"if=none,id=dkother,format=raw,file={other}", "-device", "virtio-blk-pci,drive=dkother,disable-legacy=on",
                "-device", "virtio-serial-pci,id=dkserial,disable-legacy=on", "-chardev", "null,id=dknull", "-device", "virtconsole,chardev=dknull,bus=dkserial.0",
            ]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        async Task<string> RunAsync(string program, params string[] arguments)
        {
            var result = await ExternalProcess.RunAsync(program, arguments, directory, TimeSpan.FromSeconds(60), cancellation);
            Assert.True(result.ExitCode == 0, $"{program} {string.Join(' ', arguments)}: {result.Transcript}");
            return result.StandardOutput;
        }
    }

    /// <summary>Booted from a USB stick, for which there is no driver yet: the volume that Limine read never comes.</summary>
    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task WithoutASystemVolumeThereIsStillAShell(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-drivers-{Guid.NewGuid():N}")).FullName;
        try
        {
            var empty = Path.Combine(directory, "empty.img");
            await using (var file = File.Create(empty))
                file.SetLength(1024 * 1024);
            await using var qemu = Qemu.StartTestImage(arch, image: empty, interactive: true, qemuArguments:
            [
                "-drive", $"if=none,id=dkstick,format=raw,snapshot=on,file={RepositoryLayout.ScenarioDiskImage("shell")}", "-device", "qemu-xhci",
                "-device", "usb-storage,drive=dkstick,bootindex=0",
            ]);
            var shell = new TypedShell(qemu, arch);
            await shell.SeeAsync("user init: the system is up");
            await shell.AskAsync("drv list", "(dk> )?pci 0.1.0 running, devices: [1-9][0-9]*");
            Assert.DoesNotContain("from the disk", qemu.OutputSoFar);
            Assert.DoesNotContain("panic: ", qemu.OutputSoFar);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
