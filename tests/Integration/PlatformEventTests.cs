using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The firmware's events (#66) on QEMU's q35, which has the ACPI interrupt, a fixed power button and hot-plug through the firmware's
/// methods, and on arm64's virt (#69), where an event device takes the place of the first two: a press reaches a driver, and a card plugged in behind a root port gets addresses and its driver, is ejected, and is
/// plugged in again, before and after the ACPI subsystem was killed.
/// </summary>
public sealed class PlatformEventTests
{
    private const string Pressed = "user acpi-button: the power button was pressed";
    private const string Driven = "user edu-driver: drives device [0-9]+ \\(pci:1234:11e8\\)";
    private const string Port = "rp0";
    private const string Card = "card0";
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(90);

    // virt plugs cards in natively unless it is told to leave that to the firmware's code.
    public static TheoryData<string, string[], string> Machines() => new()
    {
        { "x64", [], "user acpi: handles [1-9][0-9]* events of the platform" },
        { "arm64", ["-global", "acpi-ged.acpi-pci-hotplug-with-bridge-support=on"], "user acpi-events: handles 1 interrupts of device [0-9]+" },
    };

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task ThePowerButtonAndHotPlugWorkAlsoAfterARestart(string arch, string[] machine, string handles)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var socket = Qmp.NewSocketPath();
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: [.. CapabilityTests.FourCpus, .. machine, "-device", $"pcie-root-port,id={Port},chassis=1,slot=1", .. Qmp.Arguments(socket)],
            scenario: "shell", interactive: true);
        await using var qmp = await Qmp.ConnectAsync(socket, StepTimeout, cancellation);

        await See(qemu, "user init: the system is up", 1);
        await See(qemu, handles, 1);
        await See(qemu, "user device: acpi-button added node .*", 1);
        await PressAndPlug(qemu, qmp, 0, cancellation);

        // The shell's test mode restarts Console, then ACPI, once the shell has ended twice.
        for (var i = 1; i <= 2; i++)
        {
            await qemu.WriteInputAsync("exit\r");
            await See(qemu, "user init: restarted shell", i);
        }

        await See(qemu, "user init: restarted acpi", 1);
        await See(qemu, "user acpi: reported 0 devices; Device had [1-9][0-9]* already", 1);
        await PressAndPlug(qemu, qmp, 1, cancellation);
        Assert.False(qemu.HasExited, qemu.OutputSoFar);
    }

    // `done`: how many rounds came before.
    private static async Task PressAndPlug(ExternalProcess qemu, Qmp qmp, int done, CancellationToken cancellation)
    {
        await qmp.PowerButtonAsync(cancellation);
        await See(qemu, Pressed, done + 1);
        for (var i = 1; i <= 2; i++)
        {
            await qmp.PlugInAsync("edu", Card, Port, cancellation);
            await See(qemu, Driven, 2 * done + i);
            await qmp.AskToUnplugAsync(Card, cancellation);
            await See(qemu, @"user acpi: ejected \\_SB_\..*", 2 * done + i);
            Assert.False(await qmp.HasDeviceAsync(Card, cancellation), qemu.OutputSoFar);
        }
    }

    private static async Task See(ExternalProcess qemu, string pattern, int count) =>
        Assert.True(await qemu.WaitForLinesAsync(pattern, count, StepTimeout, TestContext.Current.CancellationToken),
            $"not {count} lines of '{pattern}'.\n{qemu.OutputSoFar}");
}
