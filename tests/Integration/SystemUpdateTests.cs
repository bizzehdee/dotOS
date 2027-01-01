using System.Text.RegularExpressions;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// A new system beside the one that runs (#166), as somebody at the shell installs it: it starts next, the one before it can be chosen in the boot menu, and the shell goes back to it.
/// Where QEMU's firmware has Secure Boot, all with it, so the chain of signatures and hashes holds for both.
/// </summary>
public sealed class SystemUpdateTests
{
    private const int FirstSector = 2048;
    private const int Sectors = 262144;             // room for the systems of three architectures
    private const int PackageSectors = FirstSector + Sectors + 2048;
    private const string From = "/Volumes/virtio-blk.[01].p1";
    private const string Written = "the one that the disk was written with";
    private const int InstallSeconds = 400;

    private static readonly (string Arch, string Directory, string Loader)[] s_platforms =
        [("x64", "x86-64", "BOOTX64.EFI"), ("arm64", "aarch64", "BOOTAA64.EFI"), ("riscv64", "riscv64", "BOOTRISCV64.EFI")];

    [Theory]
    [InlineData("x64", true)]
    [InlineData("arm64", true)]
    [InlineData("riscv64", false)]
    public async Task ASystemIsInstalledAndEitherCanBeStarted(string arch, bool secureBoot)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-system-update-{Guid.NewGuid():N}")).FullName;
        try
        {
            var system = Path.Combine(directory, "system.img");
            File.Copy(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "disk-test-shell-sealed.img")), system);
            // Only this architecture's system, as the disk has no room for two of all.
            var onSystem = $"{system}@@{(long)SystemDisk.FirstSector * SystemDisk.SectorBytes}";
            foreach (var other in s_platforms.Where(platform => platform.Arch != arch))
            {
                await RunAsync("mdel", "-i", onSystem, "::/EFI/BOOT/" + other.Loader);
                await RunAsync("mdeltree", "-i", onSystem, "::/EFI/dotOS/image/" + other.Directory);
            }

            var packages = Path.Combine(directory, "packages.img");
            await using (var file = File.Create(packages))
                file.SetLength((long)PackageSectors * SystemDisk.SectorBytes);
            await RunAsync("bash", "-c", $"printf 'label: gpt\\nstart={FirstSector}, size={Sectors}, type=linux\\n' | sfdisk --quiet \"$1\"", "sfdisk", packages);
            await RunAsync("mkfs.fat", "-F", "32", "-n", "PACKAGES", "-s", "1", "--offset", $"{FirstSector}", packages, $"{Sectors / 2}");
            await RunAsync("mcopy", "-i", $"{packages}@@{(long)FirstSector * SystemDisk.SectorBytes}",
                Path.Combine(RepositoryLayout.OutDirectory, "app-packages", "dotos-1.0.0.dkpkg"), "::/dotos.dkpkg");

            var kernel = s_platforms.Single(platform => platform.Arch == arch).Directory + "/kernel.elf";
            await using (var qemu = Start())
            {
                var shell = await ShellAsync(qemu, "image");
                await shell.SeeAsync($"user filesystem: \\S+ is mounted at {From}, fat32 'PACKAGES'");
                var at = Regex.Match(qemu.OutputSoFar, $"mounted at ({From}), fat32 'PACKAGES'").Groups[1].Value;
                await shell.AskAsync("pkg system", $"(dk> )?the system that starts is {Written}");
                await shell.AskAsync("pkg system rollback", "(dk> )?there is no other system to go back to");
                // The shell's own word does not reach what the machine starts from.
                await shell.AskAsync("rm /EFI/BOOT/limine.conf", "(dk> )?.*may not be changed: only Package changes .*");
                await shell.AskAsync($"pkg install {at}/dotos.dkpkg", "(dk> )?(installed dotos 1.0.0|not installed: 1.0.0 is installed .*)", InstallSeconds);
                await shell.AskAsync("pkg system", $"(dk> )?the system that starts is 1.0.0, and before it was {Written}");
                // It was flushed before it was reported, so the power may go now.
            }

            await using (var qemu = Start())
            {
                // The menu is of the new system's limine.conf, and its third entry starts the other loader. What it shows has no line's end, so it is not seen here:
                // the key is pressed until a kernel runs.
                for (var second = 0; second < 90 && !await qemu.WaitForLinesAsync(".*kernel file: .*", 1, TimeSpan.FromSeconds(1), cancellation); second++)
                    await qemu.WriteInputAsync("3");
                var shell = await ShellAsync(qemu, "image");
                // It was only for this once.
                await shell.AskAsync("pkg system", $"(dk> )?the system that starts is 1.0.0, and before it was {Written}");
            }

            await using (var qemu = Start())
            {
                var shell = await ShellAsync(qemu, "1.0.0");
                // Typed twice it would go forward again, so it is looked at.
                for (var tries = 0; tries < 4 && !qemu.OutputSoFar.Contains($"starts is {Written}, and before it was 1.0.0", StringComparison.Ordinal); tries++)
                {
                    await shell.AskAsync("pkg system rollback", "(dk> )?after a restart the system is .* again", 60);
                    await shell.AskAsync("pkg system", "(dk> )?the system that starts is .*, and before it was .*");
                }
            }

            await using (var qemu = Start())
            {
                var shell = await ShellAsync(qemu, "image");
                await shell.AskAsync("pkg system", $"(dk> )?the system that starts is {Written}, and before it was 1.0.0");
                Assert.DoesNotContain("panic: ", qemu.OutputSoFar);
            }

            ExternalProcess Start() => Qemu.StartTestImage(arch, image: system, interactive: true, secureBoot: secureBoot, qemuArguments:
                ["-drive", $"if=none,id=dkother,format=raw,file={packages}", "-device", "virtio-blk-pci,drive=dkother,disable-legacy=on"]);

            async Task<TypedShell> ShellAsync(ExternalProcess qemu, string from)
            {
                var shell = new TypedShell(qemu, arch);
                await shell.SeeAsync($".*kernel file: .*/EFI/dotOS/{from}/{kernel}");
                await shell.SeeAsync("user init: the system is up");
                await shell.SeeAsync("user filesystem: \\S+ is mounted at /, fat32 'DOTOS'");
                return shell;
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        Task RunAsync(string program, params string[] arguments) => SystemDisk.RunToolAsync(directory, program, arguments);
    }
}
