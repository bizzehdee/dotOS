using System.Globalization;
using System.Text.RegularExpressions;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>QEMU's Raspberry Pi 3B: our own boot shim in place of UEFI and Limine (#128), and Broadcom's interrupt controllers in place of a GIC (#130), its watchdog in place of PSCI, and the header's pins (#131).</summary>
public sealed partial class RaspberryPiTests
{
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(90);

    [Fact]
    public async Task TheBoardBootsToInitWithEverythingTheShimHandsOver()
    {
        var (lines, result) = await BootAsync(null);
        foreach (var expected in (string[])
        [
            "dotOS on Raspberry Pi 3 Model B",
            "kernel address: random",
            "firmware: Raspberry Pi",
            // The first page has the other CPUs' loops. The VideoCore keeps the last 64 MiB.
            @"  0x0000000000000000-0x0000000000000fff 4 KiB reserved",
            @"  0x[0-9a-f]+-0x000000003bffffff .*",
            @"  0x000000003c[0-9a-f]+-0x000000003c[0-9a-f]+ 1 MiB framebuffer",
            "initrd: [0-9]+ MiB",
            "interrupts: BCM2836 \\+ BCM2835, 72 inputs, described by the device tree",
            "smp: 4 CPUs reported, IPIs through BCM2836 mailbox",
            "smp: 4 CPUs online",
            "firmware console: reserved 0x3f215040",
            "user boot-framebuffer: 640x480, 32 bits per pixel, pitch 2560, published",
            "init exited with status 0",
        ])
        {
            Assert.True(SerialOutput.HasLine(lines, expected), $"No line '{expected}'.\n{result.Transcript}");
        }

        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"Expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    [Fact]
    public async Task EveryBootHasTheKernelSomewhereElseAndAPanicStillNamesItsFunctions()
    {
        var first = await SlideOfAPanic();
        var second = await SlideOfAPanic();

        Assert.True(first != 0 && second != 0 && first != second, $"The kernel was moved by 0x{first:x} and 0x{second:x}.");
    }

    [Theory]
    [InlineData("tick", "tick: 10 ticks in [0-9]+ ms")]
    [InlineData("smp", "smp: 3 IPIs sent and answered")]
    [InlineData("map-stress", null)]
    [InlineData("sched-busy", null)]
    [InlineData("sched-tickless", null)]
    [InlineData("user-threads", null)]
    [InlineData("user-faults", null)]
    [InlineData("user-kill-storm", null)]
    [InlineData("ipc-pingpong", null)]
    public async Task TheKernelsOwnTestsPassThere(string scenario, string? expected)
    {
        var (lines, result) = await BootAsync(scenario);

        if (expected is not null)
            Assert.True(SerialOutput.HasLine(lines, expected), $"{scenario}: no line '{expected}'.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{scenario}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    /// <summary>The PL011 is bit 25 of bank 2: 89.</summary>
    [Fact]
    public async Task ADevicesInterruptArrivesThroughBothControllers()
    {
        var cancellation = TestContext.Current.CancellationToken;
        await using var qemu = Qemu.StartTestImage(Qemu.RaspberryPi, scenario: "serial-receive", interactive: true);
        var waiting = await qemu.WaitForLineAsync("serial-receive: waiting", Qemu.BootTimeout, cancellation);
        if (waiting)
            await qemu.WriteInputAsync("dk\n");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
        var lines = SerialOutput.Lines(result.StandardOutput);

        Assert.True(waiting, $"The kernel never waited for input.\n{result.Transcript}");
        foreach (var value in new[] { "0x64", "0x6b", "0x0a" })
            Assert.True(SerialOutput.HasLine(lines, $"serial-receive: byte {value} on irq 89"), $"Byte {value} did not arrive.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"Expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    /// <summary>QEMU restarts for the watchdog, and ends for good when it finds the firmware's mark for that (#131).</summary>
    [Theory]
    [InlineData("restart", "guest-reset")]
    [InlineData("shutdown", "guest-shutdown")]
    public async Task TheShellStopsTheBoardThroughItsWatchdog(string command, string reason)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var socket = Qmp.NewSocketPath();
        await using var qemu = Qemu.StartTestImage(Qemu.RaspberryPi, qemuArguments: Qmp.Arguments(socket), interactive: true);
        await using var qmp = await Qmp.ConnectAsync(socket, StepTimeout, cancellation);
        var shell = new TypedShell(qemu, Qemu.RaspberryPi);
        await shell.SeeAsync("user init: the system is up");
        await shell.AskAsync(command, "user power: (turning the machine off|restarting the machine): asked for at the shell");

        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        patience.CancelAfter(StepTimeout);
        var stopped = await qmp.StopReasonAsync(patience.Token);
        var result = await qemu.WaitAsync(StepTimeout, cancellation);
        Assert.True(stopped == reason, $"Stopped as '{stopped}', not '{reason}'.\n{result.Transcript}");
        Assert.DoesNotContain("could not be restarted", result.StandardOutput);
        Assert.DoesNotContain("it is now safe", result.StandardOutput);
    }

    /// <summary>The image that every other machine starts from, as the card in the slot (#133): the shim is told which volume on it is the system's.</summary>
    [Fact]
    public async Task TheSystemRunsFromTheCardAndWhatIsWrittenIsThereAfterARestart()
    {
        var cancellation = TestContext.Current.CancellationToken;
        // In the build's own directory: a system's temporary one can be in memory.
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-pi-{Guid.NewGuid():N}")).FullName;
        try
        {
            var card = Path.Combine(directory, "card.img");
            File.Copy(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "disk.img")), card);
            await RunFromAsync("restart", async shell =>
            {
                await shell.AskAsync("append /Home/card.txt still here", "(dk> )?appended to /Home/card.txt");
                await shell.SeeAsync("user device: the drivers on the disk are known");
            });
            await RunFromAsync("shutdown", shell => shell.AskAsync("cat /Home/card.txt", "(dk> )?still here"));

            var volume = Path.Combine(directory, "system.fat");
            await SystemDisk.ExtractAsync(card, SystemDisk.FirstSector, SystemDisk.Sectors, volume, cancellation);
            var said = await ExternalProcess.RunAsync("fsck.fat", ["-n", volume], directory, StepTimeout, cancellation);
            Assert.True(said.ExitCode == 0 && FsckReport.Lines(said.StandardOutput, volume).Length == 0, said.Transcript);

            async Task RunFromAsync(string command, Func<TypedShell, Task> what)
            {
                await using var qemu = Qemu.StartTestImage(Qemu.RaspberryPi, image: card, interactive: true);
                var shell = new TypedShell(qemu, Qemu.RaspberryPi);
                await shell.SeeAsync("user init: the system is up");
                await shell.SeeAsync("user filesystem: bcm-sdhost.0.p1 is mounted at /, fat32 'DOTOS'");
                await what(shell);
                await shell.AskAsync(command, "user power: (turning the machine off|restarting the machine): asked for at the shell");
                var result = await qemu.WaitAsync(StepTimeout, cancellation);
                Assert.False(result.TimedOut, result.Transcript);
                Assert.DoesNotContain("could not write everything", result.StandardOutput);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task TheShellDrivesThePinsOfTheHeaderAndNoOthers()
    {
        await using var qemu = Qemu.StartTestImage(Qemu.RaspberryPi, interactive: true);
        var shell = new TypedShell(qemu, Qemu.RaspberryPi);
        await shell.SeeAsync("user init: the system is up");
        await shell.AskAsync("gpio 17 high", "(dk> )?gpio 17: out, high");
        await shell.AskAsync("gpio 17 low", "(dk> )?gpio 17: out, low");
        await shell.AskAsync("gpio 17 in up", "(dk> )?gpio 17: in, (high|low)");
        // The console's, and one of the SD card's.
        await shell.AskAsync("gpio 14 low", "(dk> )?gpio 14: in use by a device of the board");
        await shell.AskAsync("gpio 48", "(dk> )?gpio 48: no such pin on the header");
    }

    private static async Task<ulong> SlideOfAPanic()
    {
        var (_, result) = await BootAsync("page-fault");
        var moved = Moved().Match(result.StandardOutput);
        Assert.True(moved.Success, $"The panic does not say where the kernel is.\n{result.Transcript}");
        Assert.True(result.StandardOutput.Contains("KernelMain__Continue+0x", StringComparison.Ordinal), $"The panic names no functions.\n{result.Transcript}");
        return ulong.Parse(moved.Groups["slide"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    private static async Task<(IReadOnlyList<string> Lines, ProcessResult Result)> BootAsync(string? scenario)
    {
        await using var qemu = Qemu.StartTestImage(Qemu.RaspberryPi, scenario: scenario);
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{scenario ?? "The test boot"} did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        return (SerialOutput.Lines(result.StandardOutput), result);
    }

    [GeneratedRegex(@"kernel moved by 0x(?<slide>[0-9a-f]{8})")]
    private static partial Regex Moved();
}
