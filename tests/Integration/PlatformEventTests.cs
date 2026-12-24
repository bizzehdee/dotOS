using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The firmware's events (#66) on QEMU's q35, which has the ACPI interrupt, a fixed power button and hot-plug through the firmware's
/// methods: a press reaches a driver, and a card plugged in behind a root port gets addresses and its driver, is ejected, and is
/// plugged in again, before and after the ACPI subsystem was killed.
/// </summary>
public sealed class PlatformEventTests
{
    private const string Pressed = "user button-driver: the power button notified 128";
    private const string Driven = "user edu-driver: drives device [0-9]+ \\(pci:1234:11e8\\)";
    private const string Port = "rp0";
    private const string Card = "card0";
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(90);

    [Fact]
    public async Task ThePowerButtonAndHotPlugWorkAlsoAfterARestart()
    {
        _ = RepositoryLayout.KernelImage("x64");
        var cancellation = TestContext.Current.CancellationToken;
        var socket = Qmp.NewSocketPath();
        await using var qemu = Qemu.StartTestImage("x64", qemuArguments: [.. CapabilityTests.FourCpus, "-device", $"pcie-root-port,id={Port},chassis=1,slot=1", .. Qmp.Arguments(socket)],
            scenario: "shell", interactive: true);
        await using var qmp = await Qmp.ConnectAsync(socket, StepTimeout, cancellation);

        await See(qemu, "user init: the system is up", 1);
        await See(qemu, "user acpi: handles [1-9][0-9]* events of the platform", 1);
        await See(qemu, "user device: button-driver added node .*", 1);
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
