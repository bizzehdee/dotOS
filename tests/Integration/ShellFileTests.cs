using System.Text.RegularExpressions;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The shell's commands for files (#174) typed at the image that people start, on the system volume and on a second disk that Linux's tools made.
/// After a shutdown fsck.fat finds nothing wrong on either, and mtools every byte.
/// </summary>
public sealed class ShellFileTests
{
    private const string Label = "SECOND";
    private const string FromHost = "from the host.bin";
    private const int Bytes = 100_001;
    private const string Prompt = "(dk> )?";

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task FilesAreListedCopiedMovedAndRemoved(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        // In the build's own directory: a system's temporary one can be in memory.
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-shell-files-{Guid.NewGuid():N}")).FullName;
        try
        {
            var system = Path.Combine(directory, "disk.img");
            File.Copy(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "disk.img")), system);
            var second = Path.Combine(directory, "second.img");
            await FatImage.MakeAsync(second, Label, 1, cancellation);
            var source = Path.Combine(directory, FromHost);
            await File.WriteAllBytesAsync(source, FatImage.Pattern(Bytes), cancellation);
            await FatImage.RunAsync(directory, cancellation, "mcopy", "-i", $"{second}@@{FatImage.FirstSector * FatImage.Sector}", source, "::/");

            await using var qemu = Qemu.StartTestImage(arch, image: system, interactive: true, qemuArguments:
                [.. CapabilityTests.FourCpus, "-drive", $"if=none,id=dksecond,format=raw,file={second}", "-device", "virtio-blk-pci,drive=dksecond,disable-legacy=on"]);
            var shell = new TypedShell(qemu, arch);
            await shell.SeeAsync("user init: the system is up");
            await shell.SeeAsync("user filesystem: \\S+ is mounted at /, fat32 'DOTKERNEL'");
            await shell.SeeAsync($"user filesystem: \\S+ is mounted at /Volumes/\\S+, fat32 '{Label}'");
            var other = Regex.Match(qemu.OutputSoFar, $"is mounted at (/Volumes/\\S+), fat32 '{Label}'").Groups[1].Value;

            await shell.AskAsync("ls " + other, $".* {Bytes}  {FromHost}");
            // A command whose answer was torn by a log line is typed again, and then finds its work done.
            await shell.AskAsync("mkdir /Home/dir", Prompt + "(made /Home/dir|/Home/dir is there already)");
            await shell.AskAsync($"cp \"{other}/{FromHost}\" /Home/dir", Prompt + $"(copied .* to /Home/dir/{FromHost}|.* is there already)");
            await shell.AskAsync($"mv \"/Home/dir/{FromHost}\" /Home/dir/renamed.bin", Prompt + "(moved .* to /Home/dir/renamed.bin|there is no .*)");
            await shell.AskAsync($"cp /Home/dir/renamed.bin {other}/back.bin", Prompt + "(copied .*/back.bin|.*/back.bin is there already)");
            await shell.AskAsync($"append {other}/notes.txt first line", Prompt + "appended to .*/notes.txt");
            await shell.AskAsync($"append {other}/notes.txt second line", Prompt + "appended to .*/notes.txt");
            await shell.AskAsync($"cat {other}/notes.txt", Prompt + "second line");
            await shell.AskAsync($"mv {other}/notes.txt /Home/dir", Prompt + "(moved .* to /Home/dir/notes.txt|there is no .*)");
            await shell.AskAsync($"rm \"{other}/{FromHost}\"", Prompt + "(removed .*|there is no .*)");
            await shell.AskAsync("rm /System/Config", Prompt + "/System/Config may not be changed: .*");
            await shell.AskAsync("mkdir /Apps/mine", Prompt + "/Apps/mine may not be changed: .*");
            await shell.AskAsync("cp /Home/dir/renamed.bin /system/drivers", Prompt + "/system/drivers/renamed.bin may not be changed: .*");
            await shell.AskAsync("ls /System/Drivers", ".*[a-z]/");
            await shell.AskAsync("shutdown", "user power: turning the machine off: asked for at the shell");
            var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
            Assert.False(result.TimedOut, $"{arch}: the machine did not turn off.\n{result.Transcript}");

            var files = await FatImage.ReadAsync(second, isClean: true, $"{arch}:\n{result.Transcript}", cancellation);
            Assert.Equal(["back.bin"], Directory.GetFileSystemEntries(files).Select(Path.GetFileName));
            Assert.Equal(FatImage.Pattern(Bytes), await File.ReadAllBytesAsync(Path.Combine(files, "back.bin"), cancellation));

            var volume = Path.Combine(directory, "system.fat");
            await SystemDisk.ExtractAsync(system, SystemDisk.FirstSector, SystemDisk.Sectors, volume, cancellation);
            var check = await ExternalProcess.RunAsync("fsck.fat", ["-n", volume], directory, Qemu.BootTimeout, cancellation);
            Assert.True(check.ExitCode == 0 && FsckReport.Lines(check.StandardOutput, volume).Length == 0, $"{arch}: {check.Transcript}\n{result.Transcript}");
            foreach (var name in new[] { "Home", "System", "Apps" })
                await FatImage.RunAsync(directory, cancellation, "mcopy", "-s", "-n", "-i", volume, "::/" + name, directory);
            Assert.Equal(["notes.txt", "renamed.bin"], Directory.GetFileSystemEntries(Path.Combine(directory, "Home", "dir")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            Assert.Equal(FatImage.Pattern(Bytes), await File.ReadAllBytesAsync(Path.Combine(directory, "Home", "dir", "renamed.bin"), cancellation));
            Assert.Matches("^(first line\n)+(second line\n)+$", await File.ReadAllTextAsync(Path.Combine(directory, "Home", "dir", "notes.txt"), cancellation));
            Assert.True(Directory.Exists(Path.Combine(directory, "System", "Config")));
            Assert.False(Directory.Exists(Path.Combine(directory, "Apps", "mine")));
            Assert.False(File.Exists(Path.Combine(directory, "System", "Drivers", "renamed.bin")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
