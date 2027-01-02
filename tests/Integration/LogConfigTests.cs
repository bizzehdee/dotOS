using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The Log and Config subsystems and the trusted prompt (#60), checked by Init in the log-config scenario (Init's
/// LogConfigTests), and from here what only the serial line shows: Log's root copy has only Read, the refusals Log and
/// Config log, the crash report, and the prompt's marker stripped from another write. Then what is on the system volume.
/// </summary>
public sealed class LogConfigTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task LogConfigAndThePromptServeEachComponentAlone(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        // In the build's own directory: a system's temporary one can be in memory.
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-log-{Guid.NewGuid():N}")).FullName;
        try
        {
            var image = Path.Combine(directory, "system.img");
            File.Copy(RepositoryLayout.ScenarioDiskImage("log-config"), image);
            await RunAsync(arch, image, cancellation);
            await CheckVolumeAsync(arch, image, directory, cancellation);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // What was logged and set is on the volume (#78), which nothing wrote to after it was flushed for the last time.
    private static async Task CheckVolumeAsync(string arch, string image, string directory, CancellationToken cancellation)
    {
        var volume = image + ".fat";
        await SystemDisk.ExtractAsync(image, SystemDisk.FirstSector, SystemDisk.Sectors, volume, cancellation);
        var check = await ExternalProcess.RunAsync("fsck.fat", ["-n", volume], directory, TimeSpan.FromSeconds(60), cancellation);
        Assert.True(check.ExitCode == 0 && FsckReport.Lines(check.StandardOutput, volume) is [], $"{arch}: {check.Transcript}");
        foreach (var (file, expected) in new[]
        {
            ("/System/Logs/events-000001.log", "|info|app.log-app|greeting changed to hi\n"),
            ("/System/Logs/audit-000001.log", "refused to start app tampered-app"),
            ("/System/Logs/crash-000001.txt", "crash of app.crash-app-plain: "),
            ("/System/Config/system.input", "section system.input\nkeymap = uk\n"),
            ("/System/Config/app.log-app", "\ngreeting = hi\n"),
        })
        {
            // Settings are in two copies, written in turn: which one has the last change depends on how many saves there were (#187).
            string[] copies = file.StartsWith("/System/Config/", StringComparison.Ordinal) ? [file + ".a", file + ".b"] : [file];
            var transcripts = new List<string>();
            var isThere = false;
            foreach (var copy in copies)
            {
                var read = await ExternalProcess.RunAsync("mtype", ["-i", volume, "::" + copy], directory, TimeSpan.FromSeconds(60), cancellation);
                transcripts.Add(read.Transcript);
                isThere |= read.ExitCode == 0 && read.StandardOutput.Contains(expected, StringComparison.Ordinal);
            }

            Assert.True(isThere, $"{arch}: {file} lacks '{expected}'.\n{string.Join('\n', transcripts)}");
        }
    }

    private static async Task RunAsync(string arch, string image, CancellationToken cancellation)
    {
        await using var qemu = Qemu.StartTestImage(arch, image: image);
        var result = await qemu.WaitAsync(Qemu.BootTimeout + TimeSpan.FromSeconds(60), cancellation);
        Assert.False(result.TimedOut, $"{arch} log-config did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);

        foreach (var expected in new[]
        {
            "user log: holds endpoint\\(receive,send,duplicate,transfer\\) hardware-root\\(read\\) endpoint\\(send\\)",
            "user log-app: wrote through its own writer, and its settings and their changes came through",
            "user log: refused to mint app.other: only a delegator may mint",
            "user log: refused to mint system.evil: 'system.evil' is not a name under 'app.'",
            "user log: refused to mint app.flagged: only Init may give a writer flags",
            "user config: refused app.log-app.count: 'many' is not a int",
            "user log: crash of app.crash-app-plain: .* at \\+0x[0-9a-f]+ of build [0-9a-f]{16}, address 0x[08]\\?.*starting, and crashing on purpose",
            "user input: keymap uk",
            "user console: log-config: marker stripped.?",
            "user init: log-config: passed",
            "init exited with status 0",
        })
        {
            Assert.True(SerialOutput.HasLine(lines, expected), $"{arch}: no line '{expected}'.\n{result.Transcript}");
        }

        Assert.DoesNotContain("\u001b[7mstripped", result.StandardOutput);
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{arch}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
