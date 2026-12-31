using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>Suspending to memory (#109) on x64, the only machine of QEMU's that can. The test wakes it over QMP.</summary>
public sealed class SleepTests
{
    private const int Rounds = 10;
    private const int Sleeps = 3;
    private static readonly string[] Suspendable = ["-global", "ICH9-LPC.disable_s3=0"];

    /// <summary>SleepScenarios: clock, timers, IPIs and the other CPUs work after each time.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task TheKernelSleepsAndWakes(int cpus)
    {
        _ = RepositoryLayout.KernelImage("x64");
        var cancellation = TestContext.Current.CancellationToken;
        var socket = Qmp.NewSocketPath();
        await using var qemu = Qemu.StartTestImage("x64", scenario: "sleep", qemuArguments: [.. Suspendable, "-smp", $"{cpus}", .. Qmp.Arguments(socket)]);
        await using var qmp = await Qmp.ConnectAsync(socket, Qemu.BootTimeout, cancellation);
        for (var i = 0; i < Rounds; i++)
            await qmp.WakeWhenAsleepAsync(Qemu.BootTimeout, cancellation);
        var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
        Assert.False(result.TimedOut, result.Transcript);
        var lines = SerialOutput.Lines(result.StandardOutput);
        Assert.Equal(Rounds, lines.Count(line => line == "sleep: awake"));
        Assert.True(SerialOutput.HasLine(lines, $"sleep: threads that ran after it: {Rounds * cpus}"), result.Transcript);
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, result.Transcript);
    }

    /// <summary>
    /// The whole system, on the image that people start: an app that writes to its file all the time knows nothing of the sleeps, and the volume is in order
    /// at the end.
    /// </summary>
    [Fact]
    public Task AnAppGoesOnWritingAcrossSleeps() =>
        PowerTests.StopAsync("x64", Suspendable, "guest-shutdown", async (qemu, shell, qmp) =>
        {
            await shell.AskAsync("run closing-app polite", "user closing-app: polite works", 60);
            for (var i = 1; i <= Sleeps; i++)
            {
                await qemu.WriteInputAsync("power suspend\r");
                try
                {
                    await qmp.WakeWhenAsleepAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
                }
                catch (OperationCanceledException)
                {
                    Assert.Fail($"The machine did not fall asleep the {i}. time.\n{qemu.OutputSoFar}");
                }

                await shell.SeeAsync("(dk> )?the machine is awake again", i);
            }

            Assert.Equal(0, qemu.CountLines(".*(cannot go on after a sleep|starting it again|killed by a fault|is gone|cannot be suspended|did not come back|does not answer).*"));
            await shell.AskAsync("shutdown", "user power: turning the machine off: asked for at the shell");
        }, (log, work) =>
        {
            Assert.Contains("user closing-app: polite finished", log);
            Assert.EndsWith("working\nfinished\n", work);
        });

    [Theory]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task AMachineThatCannotSaysSo(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, scenario: "sleep");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, result.Transcript);
        Assert.True(SerialOutput.HasLine(SerialOutput.Lines(result.StandardOutput), "boot stopped: sleep: not possible here"), result.Transcript);
        Assert.Equal(Qemu.FailureExitCode, result.ExitCode);
    }
}
