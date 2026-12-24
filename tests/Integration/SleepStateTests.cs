using System.Text.RegularExpressions;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The sleep states that the ACPI subsystem reads from the firmware (#68). Nothing in the system writes them yet, so the test writes the
/// one that turns the machine off from outside, where QEMU's q35 has the control register.
/// </summary>
public sealed class SleepStateTests
{
    private const ushort Pm1aControl = 0x604;
    private const int SleepTypeShift = 10;
    private const int SleepEnable = 1 << 13;
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(90);

    [Fact]
    public async Task ThePowerOffValueTurnsTheMachineOff()
    {
        _ = RepositoryLayout.KernelImage("x64");
        var cancellation = TestContext.Current.CancellationToken;
        var socket = Qmp.NewSocketPath();
        await using var qemu = Qemu.StartTestImage("x64", qemuArguments: Qmp.Arguments(socket), scenario: "shell", interactive: true);
        await using var qmp = await Qmp.ConnectAsync(socket, StepTimeout, cancellation);
        const string states = "user acpi: the firmware's sleep states: S3 1/1 S4 2/2 S5 0/0";
        Assert.True(await qemu.WaitForLinesAsync(states, 1, StepTimeout, cancellation), qemu.OutputSoFar);
        Assert.True(await qemu.WaitForLinesAsync("user init: the system is up", 1, StepTimeout, cancellation), qemu.OutputSoFar);
        var type = int.Parse(Regex.Match(qemu.OutputSoFar, "S5 ([0-7])/").Groups[1].Value);

        // Without the enable bit nothing happens.
        await qmp.WritePortAsync(Pm1aControl, (ushort)(type << SleepTypeShift), cancellation);
        await Task.Delay(500, cancellation);
        Assert.False(qemu.HasExited, qemu.OutputSoFar);
        await qmp.WritePortAsync(Pm1aControl, (ushort)(type << SleepTypeShift | SleepEnable), cancellation);
        var result = await qemu.WaitAsync(StepTimeout, cancellation);
        Assert.False(result.TimedOut, result.Transcript);
    }
}
