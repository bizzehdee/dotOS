using DotOS.AcpiSubsystem.Aml;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;
using static DotOS.Tests.Host.Infrastructure.Asl;

namespace DotOS.Tests.Integration;

/// <summary>
/// Turning the machine off and restarting it (#79), on the image that people start: from the shell, by the power button and by a critical temperature.
/// QEMU says which of the two the system did, and fsck.fat finds nothing on the volume that an app was writing to all the time.
/// </summary>
public sealed class PowerTests
{
    private const string TurnedOff = "guest-shutdown";
    private const string Restarted = "guest-reset";
    private const string App = "closing-app";
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(90);

    [Theory]
    [InlineData("x64", "shutdown", TurnedOff)]
    [InlineData("arm64", "shutdown", TurnedOff)]
    [InlineData("riscv64", "shutdown", TurnedOff)]
    [InlineData("x64", "restart", Restarted)]
    [InlineData("arm64", "restart", Restarted)]
    [InlineData("riscv64", "restart", Restarted)]
    public Task TheShellStopsTheMachineAndLeavesACleanVolume(string arch, string command, string reason) =>
        StopAsync(arch, [], reason, async (qemu, shell, _) =>
        {
            await shell.AskAsync($"run {App} polite", $"user {App}: polite works", 60);
            // The machine stops, so the command is not typed twice unless nothing came of the first.
            await shell.AskAsync(command, "user power: (turning the machine off|restarting the machine): asked for at the shell");
        }, (log, work) =>
        {
            Assert.Contains($"user {App}: polite finished", log);
            Assert.EndsWith("working\nfinished\n", work);
        });

    /// <summary>
    /// #101. Which CPU booted differs on riscv64, so each is asked to stop, and one has to refuse. A program sees how many were on when it asked
    /// first (#229), and that number stays.
    /// </summary>
    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public Task TheShellStopsAndStartsCpusAndTheMachineStillStops(string arch) =>
        StopAsync(arch, ["-smp", "4"], TurnedOff, async (qemu, shell, _) =>
        {
            await shell.AskAsync($"run {App} count", $"user {App}: counts 4", 60);
            for (var cpu = 0; cpu < 4; cpu++)
                await shell.AskAsync($"cpu off {cpu}", $"(dk> )?cpu {cpu} (is off|is off already|has to stay on: .*)", 30);
            Assert.Equal(1, qemu.CountLines("(dk> )?cpu [0-3] has to stay on: .*"));
            await shell.AskAsync("cpu", "(dk> )?cpu 3  (on|off)");
            Assert.Equal((1, 3), (qemu.CountLines("(dk> )?cpu [0-3]  on"), qemu.CountLines("(dk> )?cpu [0-3]  off")));
            await shell.AskAsync("cpu off 4", "(dk> )?there is no cpu 4");
            await shell.AskAsync($"run {App} polite", $"user {App}: polite works", 60);
            for (var cpu = 0; cpu < 4; cpu++)
                await shell.AskAsync($"cpu on {cpu}", $"(dk> )?cpu {cpu} is on( already)?", 30);
            await shell.AskAsync($"run {App} count", $"user {App}: counts 4", 60);
            // And one stays off.
            await shell.AskAsync("cpu off 1", "(dk> )?cpu 1 (is off|is off already|has to stay on: .*)", 30);
            await shell.AskAsync($"run {App} count", $"user {App}: counts {(qemu.CountLines("(dk> )?cpu 1 has to stay on: .*") == 0 ? 3 : 4)}", 60);
            await shell.AskAsync("shutdown", "user power: turning the machine off: asked for at the shell");
        }, (log, work) =>
        {
            Assert.Contains($"user {App}: polite began with 1", log);
            Assert.Contains($"user {App}: polite still has 1", log);
            Assert.Contains($"user {App}: polite finished", log);
            Assert.EndsWith("working\nfinished\n", work);
        });

    /// <summary>#229, without a second CPU.</summary>
    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task AProgramSeesThatThereIsOneCpu(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, scenario: "shell", interactive: true);
        var shell = new TypedShell(qemu, arch);
        await shell.SeeAsync("user init: the system is up");
        await shell.AskAsync($"run {App} count", $"user {App}: counts 1", 60);
    }

    /// <summary>#102: chosen at the shell, it reaches the kernel at once, and again after a restart.</summary>
    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task ThePowerProfileIsStillThereAfterARestart(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        const string Used = "user init: the cpus go by the power profile saver";
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-power-{Guid.NewGuid():N}")).FullName;
        try
        {
            var disk = Path.Combine(directory, "disk.img");
            File.Copy(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "disk.img")), disk);
            for (var boot = 0; boot < 2; boot++)
            {
                await using var qemu = Qemu.StartTestImage(arch, qemuArguments: CapabilityTests.FourCpus, image: disk, interactive: true);
                var shell = new TypedShell(qemu, arch);
                await shell.SeeAsync("user init: the system is up");
                await shell.SeeAsync("user filesystem: \\S+ is mounted at /, fat32 'DOTOS'");
                if (boot == 0)
                {
                    await shell.AskAsync("power profile", "(dk> )?power profile: balanced");
                    await shell.AskAsync("power profile saver", "(dk> )?power profile: saver");
                }

                await shell.SeeAsync(Used);
                await shell.AskAsync("power profile", "(dk> )?power profile: saver");
                await shell.AskAsync("restart", "user power: restarting the machine: asked for at the shell");
                var result = await qemu.WaitAsync(StepTimeout, TestContext.Current.CancellationToken);
                Assert.False(result.TimedOut, result.Transcript);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    public Task ThePowerButtonDoesTheSameAlsoWhenAppsPayNoAttention(string arch) =>
        StopAsync(arch, [], TurnedOff, async (qemu, shell, qmp) =>
        {
            await shell.SeeAsync("user power: follows acpi-button.0");
            await shell.AskAsync($"run {App} deaf", $"user {App}: deaf works", 60);
            await shell.AskAsync($"run {App}", $"user {App}: plain works", 60);
            await qmp.PowerButtonAsync(TestContext.Current.CancellationToken);
            await shell.SeeAsync("user power: turning the machine off: the power button was pressed");
        }, (log, _) =>
        {
            Assert.Contains($"user api-native: {App} did not end in time", log);
            Assert.DoesNotContain("not every app could be closed", log);
        });

    [Fact]
    public async Task ACriticalTemperatureTurnsTheMachineOff()
    {
        var file = Path.Combine(Path.GetTempPath(), $"dk-ssdt-{Guid.NewGuid():N}.aml");
        await File.WriteAllBytesAsync(file, HeatingUp(), TestContext.Current.CancellationToken);
        try
        {
            await StopAsync("x64", ["-acpitable", $"file={file}"], TurnedOff,
                (_, shell, _) => shell.SeeAsync("user power: turning the machine off: acpi-thermal.0 is critically hot"), (_, _) => { });
        }
        finally
        {
            File.Delete(file);
        }
    }

    // `what` makes the machine stop. `check` gets the lines, and what closing-app left in its file when it was polite.
    internal static async Task StopAsync(string arch, string[] machine, string reason, Func<ExternalProcess, TypedShell, Qmp, Task> what, Action<string, string> check)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        // In the build's own directory: a system's temporary one can be in memory.
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-power-{Guid.NewGuid():N}")).FullName;
        try
        {
            var disk = Path.Combine(directory, "disk.img");
            File.Copy(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "disk.img")), disk);
            var socket = Qmp.NewSocketPath();
            await using var qemu = Qemu.StartTestImage(arch, qemuArguments: [.. CapabilityTests.FourCpus, .. machine, .. Qmp.Arguments(socket)], image: disk, interactive: true);
            await using var qmp = await Qmp.ConnectAsync(socket, StepTimeout, cancellation);
            var shell = new TypedShell(qemu, arch);
            await shell.SeeAsync("user init: the system is up");
            await shell.SeeAsync("user filesystem: \\S+ is mounted at /, fat32 'DOTOS'");
            await what(qemu, shell, qmp);

            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            patience.CancelAfter(StepTimeout);
            string stopped;
            try
            {
                stopped = await qmp.StopReasonAsync(patience.Token);
            }
            catch (Exception exception) when (exception is OperationCanceledException or EndOfStreamException)
            {
                stopped = exception.GetType().Name;
            }

            var result = await qemu.WaitAsync(StepTimeout, cancellation);
            Assert.True(stopped == reason, $"{arch}: stopped as '{stopped}', not '{reason}'.\n{result.Transcript}");
            foreach (var wrong in (string[])["did not end when stopped", "stopping took too long", "ended unexpectedly", "could not write everything", "not every driver finished"])
                Assert.False(result.StandardOutput.Contains(wrong, StringComparison.Ordinal), $"{arch}: {wrong}.\n{result.Transcript}");

            var volume = Path.Combine(directory, "system.fat");
            await SystemDisk.ExtractAsync(disk, SystemDisk.FirstSector, SystemDisk.PeopleSectors, volume, cancellation);
            var said = await ExternalProcess.RunAsync("fsck.fat", ["-n", volume], directory, StepTimeout, cancellation);
            Assert.True(said.ExitCode == 0 && FsckReport.Lines(said.StandardOutput, volume).Length == 0, $"{arch}: {said.Transcript}\n{result.Transcript}");
            var work = await ExternalProcess.RunAsync("mtype", ["-i", volume, $"::/Data/{App}/polite.txt"], directory, StepTimeout, cancellation);
            check(result.StandardOutput, work.StandardOutput);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A thermal zone that is critically hot from the fifth time on that it is asked, one a second.
    private static byte[] HeatingUp()
    {
        byte[] Number(ulong value) => Int(value);
        return Table("SSDT", 2, "DKHEAT",
            Scope(@"\_TZ",
                Block(AmlOp.ThermalZone, N("DKTH"),
                    Named("ASKD", Zero),
                    Named("_TZP", Number(10)),
                    Named("_CRT", Number(3700)),
                    Method("_TMP", 0,
                        Op(AmlOp.Increment, N("ASKD")),
                        If(Op(AmlOp.LogicalEqual, N("ASKD"), Number(5)), Store(Number(4), N("ASKD")), Return(Number(3800))),
                        Return(Number(3000))))));
    }
}
