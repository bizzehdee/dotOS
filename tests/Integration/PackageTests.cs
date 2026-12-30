using System.Text.RegularExpressions;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// Packages (#78) as somebody at the shell uses them, from a disk of the host's: package-app (tests/UserPrograms/PackageApp), which is not in the
/// initrd, is installed, run, updated and rolled back; after a new start it is still there; its program is changed on the disk from outside,
/// and Process refuses it; then it is removed, once without and once with its data.
/// </summary>
public sealed class PackageTests
{
    private const int Sector = 512;
    private const int FirstSector = 2048;
    private const int Sectors = 131072;
    private const string App = "package-app";
    private const string From = "/Volumes/virtio-blk.[01].p1";

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AnAppIsInstalledUpdatedRolledBackAndRemoved(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        // In the build's own directory: a system's temporary one can be in memory.
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-packages-{Guid.NewGuid():N}")).FullName;
        try
        {
            var system = Path.Combine(directory, "system.img");
            var other = Path.Combine(directory, "other.img");
            File.Copy(RepositoryLayout.ScenarioDiskImage("shell"), system);
            await using (var file = File.Create(other))
                file.SetLength((long)(FirstSector + Sectors + 2048) * Sector);
            await RunAsync("bash", "-c", $"printf 'label: gpt\\nstart={FirstSector}, size={Sectors}, type=linux\\n' | sfdisk --quiet \"$1\"", "sfdisk", other);
            await RunAsync("mkfs.fat", "-F", "32", "-n", "PACKAGES", "-s", "1", "--offset", $"{FirstSector}", other, $"{Sectors / 2}");
            var on = $"{other}@@{(long)FirstSector * Sector}";
            foreach (var package in (string[])["package-app-1.0.0.dkpkg", "package-app-1.1.0.dkpkg", "another-key.dkpkg"])
                await RunAsync("mcopy", "-i", on, Path.Combine(RepositoryLayout.OutDirectory, "app-packages", package), "::/" + package);
            var damaged = Path.Combine(directory, "damaged.dkpkg");
            var bytes = await File.ReadAllBytesAsync(Path.Combine(RepositoryLayout.OutDirectory, "app-packages", "package-app-1.1.0.dkpkg"), cancellation);
            // Each program's archive ends in zeros, so a change in the last file's text: resources/words.txt.
            bytes[^3] ^= 1;
            await File.WriteAllBytesAsync(damaged, bytes, cancellation);
            await RunAsync("mcopy", "-i", on, damaged, "::/damaged.dkpkg");

            await using (var qemu = Start())
            {
                var shell = new TypedShell(qemu, arch);
                await shell.SeeAsync("user init: the system is up");
                await shell.SeeAsync($"user filesystem: \\S+ is mounted at {From}, fat32 'PACKAGES'");
                var at = Regex.Match(qemu.OutputSoFar, $"mounted at ({From}), fat32 'PACKAGES'").Groups[1].Value;
                await shell.AskAsync("pkg list", "(dk> )?no app is installed");
                await shell.AskAsync("run " + App, $"(dk> )?no app is called {App}");
                await shell.AskAsync($"pkg install {at}/another-key.dkpkg", "(dk> )?not installed: it is signed with another key .*", 60);
                await shell.AskAsync($"pkg install {at}/nothing.dkpkg", $"(dk> )?there is no {at}/nothing.dkpkg");

                await Install(shell, at, "1.0.0");
                await shell.AskAsync($"{App} one two", $"user {App}: version 1.0.0 with 'one two' after 0 runs");
                await shell.AskAsync($"pkg install {at}/damaged.dkpkg", "(dk> )?not installed: resources/words.txt is not the file that was signed .*", 60);
                await Install(shell, at, "1.1.0");
                await shell.AskAsync("pkg list", $"(dk> )?{App} 1.1.0, and 1.0.0 to roll back to");
                await shell.AskAsync("run " + App, $"user {App}: version 1.1.0 with '' after [1-9][0-9]* runs");
                await shell.SeeAsync($".*{App} ended with status 0", 1);
                await shell.AskAsync($"pkg install {at}/package-app-1.0.0.dkpkg", "(dk> )?not installed: 1.1.0 is installed .*", 60);
                // Typed twice it would go forward again, so it is looked at with the list.
                for (var tries = 0; tries < 4 && !qemu.OutputSoFar.Contains($"{App} 1.0.0, and 1.1.0 to roll back to", StringComparison.Ordinal); tries++)
                {
                    await shell.AskAsync($"pkg rollback {App}", $"(dk> )?{App} is 1.[01].0 again", 60);
                    await shell.AskAsync("pkg list", $"(dk> )?{App} 1.[01].0, and 1.[01].0 to roll back to");
                }

                await shell.AskAsync("run " + App, $"user {App}: version 1.0.0 with '' after [1-9][0-9]* runs");
                // Every change was flushed before it was reported, so the power may go now.
            }

            var volume = system + ".fat";
            await SystemDisk.ExtractAsync(system, SystemDisk.FirstSector, SystemDisk.Sectors, volume, cancellation);
            Assert.Contains("rolled package-app back to 1.0.0", await TypeAsync("/System/Logs/audit-000001.log"), StringComparison.Ordinal);
            Assert.Equal("a resource of package-app\n", await TypeAsync($"/Apps/{App}/000001/files/resources/words.txt"));

            // A byte of the program itself, in the middle of it.
            var onSystem = $"{system}@@{(long)SystemDisk.FirstSector * Sector}";
            var program = Path.Combine(directory, "program.tar");
            await RunAsync("mcopy", "-n", "-i", onSystem, $"::/Apps/{App}/000001/files/{App}", program);
            // The same program where it is only a file: nothing starts it from there (#228).
            await RunAsync("mcopy", "-o", "-i", onSystem, program, $"::/Data/{App}/{App}");
            await RunAsync("mcopy", "-o", "-i", onSystem, program, "::/Shared/stray-app");
            await RunAsync("mcopy", "-o", "-i", onSystem, program, $"::/Shared/{App}");
            var changed = await File.ReadAllBytesAsync(program, cancellation);
            changed[changed.Length / 2] ^= 1;
            await File.WriteAllBytesAsync(program, changed, cancellation);

            await using (var qemu = Start())
            {
                var shell = new TypedShell(qemu, arch);
                await shell.SeeAsync("user init: the system is up");
                await shell.SeeAsync("user filesystem: \\S+ is mounted at /, fat32 'DOTOS'");
                await shell.AskAsync("pkg list", $"(dk> )?{App} 1.0.0, and 1.1.0 to roll back to");
                await shell.AskAsync("run " + App, $"user {App}: version 1.0.0 with '' after [1-9][0-9]* runs");
            }

            await RunAsync("mcopy", "-o", "-i", onSystem, program, $"::/Apps/{App}/000001/files/{App}");
            await using (var qemu = Start())
            {
                var shell = new TypedShell(qemu, arch);
                await shell.SeeAsync("user init: the system is up");
                await shell.SeeAsync("user filesystem: \\S+ is mounted at /, fat32 'DOTOS'");
                await shell.SeeAsync($"user filesystem: \\S+ is mounted at {From}, fat32 'PACKAGES'");
                var at = Regex.Match(qemu.OutputSoFar, $"mounted at ({From}), fat32 'PACKAGES'").Groups[1].Value;
                await shell.AskAsync("run " + App, $"user process: refused to start {App}: the (ELF|manifest) does not match the record");
                await shell.AskAsync("pkg uninstall " + App, $"(dk> )?remove what {App} has in /Data too.*");
                await shell.AskAsync("no", $"(dk> )?removed {App}; its data is still in /Data/{App}", 60);
                await shell.AskAsync("run " + App, $"(dk> )?no app is called {App}");
                // Its own data still has the program, signed and whole, as has the shared directory.
                await shell.AskAsync($"ls /Data/{App}", $".*  {App}");
                await shell.AskAsync("ls /Shared", ".*  stray-app");
                foreach (var name in new[] { App, "stray-app", "/Shared/stray-app", $"/Shared/{App}", $"/Data/{App}/{App}", $"../Data/{App}/{App}" })
                {
                    await shell.AskAsync(name, $"(dk> )?{Regex.Escape(name)}: no such command or app; try help");
                    await shell.AskAsync("run " + name, $"(dk> )?(no app is called {Regex.Escape(name)})");
                }

                Assert.Equal(1, qemu.CountLines($"user process: refused to start .*"));
                await Install(shell, at, "1.0.0");
                await shell.AskAsync("run " + App, $"user {App}: version 1.0.0 with '' after [1-9][0-9]* runs");
                await shell.AskAsync("pkg uninstall " + App, $"(dk> )?remove what {App} has in /Data too.*");
                await shell.AskAsync("yes", $"(dk> )?removed {App} and its data", 60);
                await Install(shell, at, "1.1.0");
                await shell.AskAsync("run " + App, $"user {App}: version 1.1.0 with '' after 0 runs");
                Assert.DoesNotContain("panic: ", qemu.OutputSoFar);
            }

            ExternalProcess Start() => Qemu.StartTestImage(arch, image: system, interactive: true, qemuArguments:
                ["-drive", $"if=none,id=dkother,format=raw,file={other}", "-device", "virtio-blk-pci,drive=dkother,disable-legacy=on"]);

            async Task<string> TypeAsync(string file)
            {
                var read = await ExternalProcess.RunAsync("mtype", ["-i", volume, "::" + file], directory, TimeSpan.FromSeconds(60), cancellation);
                Assert.True(read.ExitCode == 0, $"{arch}: {file}: {read.Transcript}");
                return read.StandardOutput;
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        Task RunAsync(string program, params string[] arguments) => SystemDisk.RunToolAsync(directory, program, arguments);
    }

    // Typed again when its answer was split: then the version is there already.
    private static Task Install(TypedShell shell, string at, string version) =>
        shell.AskAsync($"pkg install {at}/{App}-{version}.dkpkg", $"(dk> )?(installed {App} {version}|not installed: {version} is installed .*)", 60);
}
