using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The shell (#149) as a person at the serial line uses it, in a system that stays up: its commands, a driver killed and
/// restarted, the shell ended and started again, then Console killed and restarted (by Init, once the shell has ended twice)
/// with the shell finding it again. On x64 also through the PS/2 keyboard, before and after its driver is killed.
/// </summary>
public sealed class ShellTests
{
    private const string Utc = "(dk> )?20[0-9][0-9]-[01][0-9]-[0-3][0-9] [0-2][0-9]:[0-5][0-9]:[0-5][0-9] UTC.*";
    private const string Killed = "boot-clock";
    private const int Pastes = 12;
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(15);

    // QEMU itself answers DHCP and pings, and leads nowhere else.
    private static readonly string[] Network = ["-netdev", "user,id=net0,net=10.0.11.0/24,restrict=on", "-device", "virtio-net-pci-non-transitional,netdev=net0"];

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheShellRunsAndEverySubsystemComesBack(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var socket = Qmp.NewSocketPath();
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: [.. Qmp.Arguments(socket), .. Network], scenario: "shell", interactive: true);
        await using var qmp = await Qmp.ConnectAsync(socket, StepTimeout, cancellation);
        var shell = new TypedShell(qemu, arch);

        await shell.SeeAsync("user init: the system is up");
        await shell.SeeAsync("user console: holds endpoint\\(receive\\) endpoint\\(send\\) endpoint\\(send\\) serial-console\\(read,write\\)");
        await shell.SeeAsync("user shell: holds( endpoint\\(send\\)){6} -( endpoint\\(send\\)){3}");
        await shell.SeeAsync($"user device: {Killed} added node .*");
        await shell.AskAsync("time", Utc);
        await shell.AskAsync("devices", " *bus:pci-host +pci");
        await shell.AskAsync("devices", " *pci:[0-9a-f:]+ +-");
        await shell.AskAsync("drv list", $"(dk> )?{Killed} [0-9.]+ running, devices: 1");

        // Its address comes by DHCP, so it may still be on its way.
        await shell.AskAsync("net", " *10\\.0\\.11\\.15/24");
        // An app like others (#228): the owner is asked once for each part of the network.
        await qemu.WriteInputAsync("ping 10.0.11.2\r");
        await shell.AnswerAsync("May the app ping talk to the local network", "y");
        await shell.AskAsync("ping 10.0.11.2", "4 of 4 answered", 30);
        await qemu.WriteInputAsync("ping ::1\r");
        await shell.AnswerAsync("May the app ping talk to other programs on this machine", "n");
        await shell.AskAsync("ping ::1", "(dk> )?it may not use that part of the network; see app permissions ping");
        await shell.AskAsync("app allow ping network-machine", "(dk> )?(ping: network-machine: yes|that could not be kept.*)");
        await shell.AskAsync("ping ::1", "answer from ::1 after [0-9]+\\.[0-9][0-9] ms");
        Assert.Equal(2, qemu.CountLines(".*May the app ping .*"));

        // By its name alone, and with run; a program of the system that is no app is none.
        await shell.AskAsync("hello-app b a", "(dk> )?started hello-app");
        await shell.SeeAsync(".*hello-app ended with status 0");
        await shell.AskAsync("network", "(dk> )?network: no such command or app; try help");
        await shell.AskAsync("nothing-like-it", "(dk> )?nothing-like-it: no such command or app; try help");

        // Pasted text, longer than any UART's FIFO: receiving must survive it (#151).
        for (var i = 0; i < Pastes; i++)
        {
            await qemu.WriteInputAsync(string.Concat(Enumerable.Repeat("pasted text that is long enough to fill the FIFO\r", 8)));
            await Task.Delay(1000, cancellation);
        }

        await shell.AskAsync("time", Utc);

        await shell.AskAsync("drv kill " + Killed, $"user device: {Killed} ended unexpectedly; restarting it");
        await shell.SeeAsync($"user device: {Killed} added node .*", 2);

        if (arch == "x64")
        {
            await shell.SeeAsync("user device: ps2 added node .*");
            await Type(qemu, qmp, "time");
            await shell.AskAsync("drv kill ps2", "user device: ps2 ended unexpectedly; restarting it");
            await shell.SeeAsync("user device: ps2 added node .*", 2);
            await Type(qemu, qmp, "time");
        }

        // Ended twice, used in between; then Init kills Console, and the shell opens a session with the new one.
        await shell.AskAsync("exit", "user init: restarted shell");
        await shell.AskAsync("time", Utc);
        await shell.AskAsync("exit", "user init: restarted shell");
        await shell.SeeAsync("user init: restarted console");
        await shell.SeeAsync("user console: serving", 2);
        await shell.AskAsync("time", Utc);
        Assert.False(qemu.HasExited, $"{arch}: the system did not stay up.\n{qemu.OutputSoFar}");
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
