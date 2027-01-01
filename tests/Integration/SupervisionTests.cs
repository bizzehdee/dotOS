using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The supervision tree (#58). In the supervision scenario Init ends each subsystem as a crash would, and checks it came back
/// working through a capability made before the end (Init's SupervisionTests). It also gives Time up after repeated crashes
/// and starts it again, and has ApiNative restart crash-app (restart = on-crash) until it gives up, but not crash-app-plain.
/// In core-loss, Init ends Process: Init reports the core of the system lost and exits with 3, and the kernel restarts the
/// machine, which ends QEMU under -no-reboot.
/// </summary>
public sealed class SupervisionTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    // The boot, six restarts, the back-off of Time's give-up and crash-app's, with room for a loaded machine.
    private static readonly TimeSpan Timeout = Qemu.BootTimeout + TimeSpan.FromSeconds(180);

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task EverySubsystemComesBackOnTheSameEndpoint(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, scenario: "supervision");
        var result = await qemu.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} supervision did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);

        // riscv64 has no ACPI tables, so no ACPI subsystem (#62).
        string[] acpi = arch == "riscv64" ? [] :
        [
            "user init: supervision: ACPI loads the firmware's tables again",
            "user init: supervision: Restarting acpi leaves Init no extra capabilities",
            "user init: supervision: ACPI tells Power, and nobody else, about sleep",
            "user init: supervision: Device lets ACPI's capability report devices and nothing else",
        ];
        foreach (var expected in new[]
        {
            "user init: name ended unexpectedly \\(killed\\)",
            "user init: restarted name",
            "user init: supervision: Name registers and looks up",
            "user init: supervision: Input takes a subscription and a key",
            "user init: supervision: Console after Input's restart turns typed keys into a line",
            "user init: supervision: Console writes and reads a line",
            "user init: supervision: Time has UTC again from the clock drivers",
            "user init: supervision: Device runs the platform's drivers again",
            "user init: supervision: ApiNative starts an app",
            "user init: supervision: Permissions lets an app have what the owner does",
            "user init: supervision: Restarting permissions leaves Init no extra capabilities",
            "user init: supervision: ApiNative starts one app after another without keeping capabilities",
            "user init: supervision: Restarting input leaves Init no extra capabilities",
            "user init: supervision: Restarting console leaves Init no extra capabilities",
            "user init: supervision: Restarting device leaves Init no extra capabilities",
            "user init: supervision: Restarting api-native leaves Init no extra capabilities",
            "user init: supervision: Restarting time leaves Init no extra capabilities",
            "user init: supervision: A hog took all the memory it could get",
            "user init: supervision: Device beside a hog runs the platform's drivers again",
            "user init: supervision: Console beside a hog writes and reads a line",
            "user init: supervision: The hog was refused memory, and not ended",
            "user init: time ended 6 times in a minute; running without it",
            "user init: supervision: Time was given up on after repeated crashes",
            "user init: supervision: Input with Time given up on still works",
            "user init: supervision: Time was started again after it was given up on",
            "user api-native: crash-app crashed; restarting it",
            "user api-native: crash-app crashed 6 times in a minute; not restarting it",
            "user api-native: crash-app-plain crashed; its manifest does not ask for a restart",
            "user init: supervision: passed",
            "init exited with status 0",
        }.Concat(acpi))
        {
            Assert.True(SerialOutput.HasLine(lines, expected), $"{arch}: no line '{expected}'.\n{result.Transcript}");
        }

        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{arch}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task LosingProcessRestartsTheMachine(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, scenario: "core-loss");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} core-loss did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);

        Assert.True(SerialOutput.HasLine(lines, "user init: the core of the system is lost: process ended; the machine must restart"),
            $"{arch}: Init did not report the core lost.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "init exited with status 3"), $"{arch}: Init did not exit with the core-loss code.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "restarting the machine: init lost the core of the system"),
            $"{arch}: the kernel did not restart the machine.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.ResetExitCode, $"{arch}: expected QEMU to end through the reset ({Qemu.ResetExitCode}).\n{result.Transcript}");
    }
}
