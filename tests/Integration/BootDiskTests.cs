using System.Text.RegularExpressions;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The disks that PCs start from (#136): the image is written to one that is larger, and the system runs from it, once and again after a restart.
/// </summary>
public sealed class BootDiskTests
{
    private const string Prompt = "(dk> )?";
    private const long MoreBytes = 64 * 1024 * 1024;
    private const int ExtraSectors = 40960;

    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(90);

    // The firmware for riscv64 sees a stick behind a hub, but does not start from it.
    public static TheoryData<string, bool> Sticks => new() { { "x64", false }, { "arm64", false }, { "riscv64", false }, { "x64", true }, { "arm64", true } };

    [Theory]
    [MemberData(nameof(Sticks))]
    public async Task TheSystemRunsFromAUsbStick(string arch, bool isBehindAHub)
    {
        string[] hub = isBehindAHub ? ["-device", "usb-hub,bus=dkusb.0,port=1"] : [];
        await RunTwiceAsync(arch, "usb-storage", disk =>
        [
            "-device", "qemu-xhci,id=dkusb", .. hub,
            "-drive", $"if=none,id=dkstick,format=raw,file={disk}", "-device", $"usb-storage,bus=dkusb.0,port={(isBehindAHub ? "1.2" : "2")},drive=dkstick,bootindex=0",
        ]);
    }

    /// <summary>With one more that has a GPT, and one that has an MBR.</summary>
    [Fact]
    public async Task TheSystemRunsFromASataDiskAndReadsAndWritesOthers()
    {
        var directory = MakeDirectory();
        try
        {
            var (gpt, mbr) = (Path.Combine(directory, "gpt.img"), Path.Combine(directory, "mbr.img"));
            await MakeAsync(gpt, "gpt", "uefi", "GPTDISK");
            await MakeAsync(mbr, "dos", "c", "MBRDISK");
            var run = 0;
            await RunTwiceAsync("x64", "ahci", disk =>
            [
                "-device", "ahci,id=dkahci",
                "-drive", $"if=none,id=dkgpt,format=raw,file={gpt}", "-device", "ide-hd,bus=dkahci.0,drive=dkgpt",
                "-drive", $"if=none,id=dkmbr,format=raw,file={mbr}", "-device", "ide-hd,bus=dkahci.1,drive=dkmbr",
                "-drive", $"if=none,id=dkdisk,format=raw,file={disk}", "-device", "ide-hd,bus=dkahci.4,drive=dkdisk,bootindex=0",
            ], async (qemu, shell) =>
            {
                run++;
                foreach (var label in (string[])["GPTDISK", "MBRDISK"])
                {
                    await shell.SeeAsync($"user filesystem: \\S+ is mounted at /Volumes/ahci\\S+, fat32 '{label}'");
                    var at = Regex.Match(qemu.OutputSoFar, $"is mounted at (/Volumes/\\S+), fat32 '{label}'").Groups[1].Value;
                    if (run == 2)
                        await shell.AskAsync($"cat {at}/1.txt", $"{Prompt}on {label} 1");
                    await shell.AskAsync($"append {at}/{run}.txt on {label} {run}", $"{Prompt}appended to {at}/{run}.txt");
                }
            });
            foreach (var disk in (string[])[gpt, mbr])
                await CheckAsync(disk, SystemDisk.FirstSector, ExtraSectors, directory);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        async Task MakeAsync(string disk, string table, string type, string label)
        {
            await using (var file = File.Create(disk))
                file.SetLength((SystemDisk.FirstSector + ExtraSectors + 2048L) * SystemDisk.SectorBytes);
            await SystemDisk.RunToolAsync(directory, "bash", "-c", $"printf 'label: {table}\\nstart={SystemDisk.FirstSector}, size={ExtraSectors}, type={type}\\n' | sfdisk --quiet \"$1\"", "sfdisk", disk);
            await SystemDisk.RunToolAsync(directory, "mkfs.fat", "-F", "32", "-n", label, "-s", "1", "--offset", $"{SystemDisk.FirstSector}", disk, $"{ExtraSectors / 2}");
        }
    }

    private static async Task RunTwiceAsync(string arch, string driver, Func<string, string[]> devices, Func<ExternalProcess, TypedShell, Task>? also = null)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var directory = MakeDirectory();
        try
        {
            // The machine has another disk, with nothing on it.
            var (empty, disk) = (Path.Combine(directory, "empty.img"), Path.Combine(directory, "disk.img"));
            await using (var file = File.Create(empty))
                file.SetLength(1024 * 1024);
            File.Copy(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "disk.img")), disk);
            await using (var file = File.OpenWrite(disk))
                file.SetLength(file.Length + MoreBytes);
            var before = await OutsideAsync(disk);

            await RunAsync("restart", async (qemu, shell) =>
            {
                await shell.AskAsync("append /Home/kept.txt still here", Prompt + "appended to /Home/kept.txt");
                await shell.SeeAsync("user device: the drivers on the disk are known");
                if (also is not null)
                    await also(qemu, shell);
            });
            await RunAsync("shutdown", async (qemu, shell) =>
            {
                await shell.AskAsync("cat /Home/kept.txt", Prompt + "still here");
                if (also is not null)
                    await also(qemu, shell);
            });

            Assert.Equal(before, await OutsideAsync(disk));
            await CheckAsync(disk, SystemDisk.FirstSector, SystemDisk.PeopleSectors, directory);

            async Task RunAsync(string command, Func<ExternalProcess, TypedShell, Task> what)
            {
                await using var qemu = Qemu.StartTestImage(arch, image: empty, interactive: true, qemuArguments: devices(disk));
                var shell = new TypedShell(qemu, arch);
                await shell.SeeAsync("user init: the system is up");
                await shell.SeeAsync($"user filesystem: {driver}\\S+\\.p1 is mounted at /, fat32 'DOTOS'");
                await what(qemu, shell);
                await shell.AskAsync(command, "user power: (turning the machine off|restarting the machine): asked for at the shell");
                var result = await qemu.WaitAsync(StepTimeout, cancellation);
                Assert.False(result.TimedOut, result.Transcript);
                Assert.DoesNotContain("could not write everything", result.StandardOutput);
                Assert.DoesNotContain("panic: ", result.StandardOutput);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        // The tables, and what is behind the image.
        static async Task<byte[]> OutsideAsync(string disk)
        {
            await using var file = File.OpenRead(disk);
            var first = new byte[SystemDisk.FirstSector * SystemDisk.SectorBytes];
            await file.ReadExactlyAsync(first);
            file.Position = (SystemDisk.FirstSector + (long)SystemDisk.PeopleSectors) * SystemDisk.SectorBytes;
            var hash = await System.Security.Cryptography.SHA256.HashDataAsync(file);
            return [.. System.Security.Cryptography.SHA256.HashData(first), .. hash];
        }
    }

    private static async Task CheckAsync(string disk, int firstSector, int sectors, string directory)
    {
        var volume = disk + ".fat";
        await SystemDisk.ExtractAsync(disk, firstSector, sectors, volume, TestContext.Current.CancellationToken);
        var said = await ExternalProcess.RunAsync("fsck.fat", ["-n", volume], directory, StepTimeout, TestContext.Current.CancellationToken);
        Assert.True(said.ExitCode == 0 && FsckReport.Lines(said.StandardOutput, volume).Length == 0, said.Transcript);
    }

    // In the build's own directory: a system's temporary one can be in memory.
    private static string MakeDirectory() => Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-boot-{Guid.NewGuid():N}")).FullName;
}
