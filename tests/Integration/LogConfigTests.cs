using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The Log and Config subsystems and the trusted prompt (#60), checked by Init in the log-config scenario (Init's
/// LogConfigTests), and from here what only the serial line shows: Log's root copy has only Read, the refusals Log and
/// Config log, the crash report, and the prompt's marker stripped from another write.
/// </summary>
public sealed class LogConfigTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task LogConfigAndThePromptServeEachComponentAlone(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, scenario: "log-config");
        var result = await qemu.WaitAsync(Qemu.BootTimeout + TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} log-config did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);

        foreach (var expected in new[]
        {
            "user process: log: holds endpoint\\(receive,send,duplicate,transfer\\) hardware-root\\(read\\)",
            "user process: log-app: wrote through its own writer, and its settings and their changes came through",
            "user process: log: refused to mint app.other: only a delegator may mint",
            "user process: log: refused to mint system.evil: 'system.evil' is not a name under 'app.'",
            "user process: log: refused to mint app.flagged: only Init may give a writer flags",
            "user process: config: refused app.log-app.count: 'many' is not a int",
            "user process: log: crash of app.crash-app-plain: .* at pc 0x[0-9a-f]{16}.*crash-app: starting, and crashing on purpose",
            "user process: input: keymap uk",
            "user process: log-config: marker stripped.?",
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
