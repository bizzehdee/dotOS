using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The shell (#149) as a person at the serial line uses it, in a system that stays up: its commands, a driver killed and
/// restarted, the shell ended and started again, then Console killed and restarted (by Init, once the shell has ended twice)
/// with the shell finding it again. On x64 also through the PS/2 keyboard, before and after its driver is killed.
/// Kernel log lines share the port and can split a line, so a command whose answer was not seen is typed again.
/// </summary>
public sealed class ShellTests
{
    private const string Utc = "(dk> )?20[0-9][0-9]-[01][0-9]-[0-3][0-9] [0-2][0-9]:[0-5][0-9]:[0-5][0-9] UTC.*";
    private const string Killed = "boot-clock";
    private const int Pastes = 12;
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(15);

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheShellRunsAndEverySubsystemComesBack(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var socket = Qmp.NewSocketPath();
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: Qmp.Arguments(socket), scenario: "shell", interactive: true);
        await using var qmp = await Qmp.ConnectAsync(socket, StepTimeout, cancellation);

        await See(qemu, arch, "user init: the system is up", 1);
        await See(qemu, arch, "user console: holds endpoint\\(receive\\) endpoint\\(send\\) endpoint\\(send\\) serial-console\\(read,write\\)", 1);
        await See(qemu, arch, "user shell: holds endpoint\\(send\\) endpoint\\(send\\) endpoint\\(send\\)", 1);
        await See(qemu, arch, $"user device: {Killed} added node .*", 1);
        await Ask(qemu, arch, "time", Utc);
        await Ask(qemu, arch, "devices", " *bus:pci-host +pci");
        await Ask(qemu, arch, "devices", " *pci:[0-9a-f:]+ +-");
        await Ask(qemu, arch, "drv list", $"(dk> )?{Killed} [0-9.]+ running, devices: 1");

        // Pasted text, longer than any UART's FIFO: receiving must survive it (#151).
        for (var i = 0; i < Pastes; i++)
        {
            await qemu.WriteInputAsync(string.Concat(Enumerable.Repeat("pasted text that is long enough to fill the FIFO\r", 8)));
            await Task.Delay(1000, cancellation);
        }

        await Ask(qemu, arch, "time", Utc);

        await Ask(qemu, arch, "drv kill " + Killed, $"user device: {Killed} ended unexpectedly; restarting it");
        await See(qemu, arch, $"user device: {Killed} added node .*", 2);

        if (arch == "x64")
        {
            await See(qemu, arch, "user device: ps2 added node .*", 1);
            await Type(qemu, qmp, "time");
            await Ask(qemu, arch, "drv kill ps2", "user device: ps2 ended unexpectedly; restarting it");
            await See(qemu, arch, "user device: ps2 added node .*", 2);
            await Type(qemu, qmp, "time");
        }

        // Ended twice, used in between; then Init kills Console, and the shell opens a session with the new one.
        await Ask(qemu, arch, "exit", "user init: restarted shell");
        await Ask(qemu, arch, "time", Utc);
        await Ask(qemu, arch, "exit", "user init: restarted shell");
        await See(qemu, arch, "user init: restarted console", 1);
        await See(qemu, arch, "user console: serving", 2);
        await Ask(qemu, arch, "time", Utc);
        Assert.False(qemu.HasExited, $"{arch}: the system did not stay up.\n{qemu.OutputSoFar}");
    }

    private static async Task See(ExternalProcess qemu, string arch, string pattern, int count) =>
        Assert.True(await qemu.WaitForLinesAsync(pattern, count, StepTimeout, TestContext.Current.CancellationToken),
            $"{arch}: not {count} lines of '{pattern}'.\n{qemu.OutputSoFar}");

    // Types a command until a new line matches.
    private static async Task Ask(ExternalProcess qemu, string arch, string command, string pattern)
    {
        var before = qemu.CountLines(pattern);
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await qemu.WriteInputAsync(command + "\r");
            if (await qemu.WaitForLinesAsync(pattern, before + 1, AnswerTimeout, TestContext.Current.CancellationToken))
                return;
        }

        Assert.Fail($"{arch}: '{command}' never gave '{pattern}'.\n{qemu.OutputSoFar}");
    }

    private static async Task Type(ExternalProcess qemu, Qmp qmp, string command)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var before = qemu.CountLines(Utc);
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await qmp.TypeAsync([.. command.Select(c => c.ToString()), "ret"], cancellation);
            if (await qemu.WaitForLinesAsync(Utc, before + 1, AnswerTimeout, cancellation))
                return;
        }

        Assert.Fail($"The PS/2 keyboard did not reach the shell.\n{qemu.OutputSoFar}");
    }
}
