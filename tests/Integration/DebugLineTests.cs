using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The line for GDB beside the one for <c>dk deploy</c> in a system that stays up (#196): each service finds its own by name, in whichever order the
/// two devices come, and Debug runs only where its line is. A package is deployed and then debugged in the same boot.
/// </summary>
public sealed class DebugLineTests
{
    private const string App = "package-app";
    private const string DebugQuestion = "Let a debugger on this machine's debug port read all logs, and start, read, change and stop apps until it restarts?";
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(120);

    // For its first second a question takes no answer.
    private static readonly TimeSpan BeforeAnAnswer = TimeSpan.FromSeconds(3);

    [Theory]
    [InlineData("x64", false)]
    [InlineData("x64", true)]
    [InlineData("arm64", false)]
    [InlineData("arm64", true)]
    [InlineData("riscv64", false)]
    [InlineData("riscv64", true)]
    public async Task AnAppIsDeployedAndThenDebugged(string arch, bool debugFirst)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var deployPort = DebugTests.FreeLoopbackPort();
        var debugPort = DebugTests.FreeLoopbackPort();
        await using var qemu = Qemu.StartTestImage(arch, scenario: "shell", interactive: true, deployPort: deployPort, debugPort: debugPort, debugFirst: debugFirst);
        var shell = new TypedShell(qemu, arch);
        await shell.SeeAsync("user init: the system is up");
        await shell.SeeAsync("user deploy: listening on dotos.deploy");
        await shell.SeeAsync("user debug: listening on dotos.debug");
        await shell.SeeAsync("user device: the drivers on the disk are known");
        await shell.SeeAsync("user filesystem: \\S+ is mounted at /, fat32 'DOTOS'");

        var asked = new TaskCompletionSource();
        var deployed = DeployTests.DeployAsync(deployPort, "package-app-1.0.0.dkpkg", asked);
        await Task.WhenAny(asked.Task, deployed);
        await Task.Delay(BeforeAnAnswer, cancellation);
        await qemu.WriteInputAsync("y\r");
        Assert.Equal((true, "installed package-app 1.0.0"), await deployed);
        await shell.AskAsync($"run {App} wait", $"user {App}: version 1.0.0 with 'wait' after .*");

        // A yes to one is no yes to the other.
        var before = await DebugTests.Gdb(debugPort, ["monitor apps", "monitor enable"], cancellation);
        Assert.Contains("developer mode is off", before.Transcript, StringComparison.Ordinal);
        Assert.DoesNotContain(App, before.Transcript, StringComparison.Ordinal);
        await Task.Delay(BeforeAnAnswer, cancellation);
        await qemu.WriteInputAsync("y\r");
        await shell.SeeAsync("user process: developer mode: on until restart");
        Assert.Contains(DebugQuestion, qemu.OutputSoFar, StringComparison.Ordinal);

        var listed = await DebugTests.Gdb(debugPort, ["monitor apps"], cancellation);
        var id = listed.Transcript.Split('\n').FirstOrDefault(line => line.TrimEnd().EndsWith("  " + App, StringComparison.Ordinal))?.Trim().Split(' ')[0];
        Assert.True(id is not null, $"{arch}: {App} is not listed.\n{listed.Transcript}\n{qemu.OutputSoFar}");
        var gdb = await DebugTests.Gdb(debugPort, [$"attach {id}", "info threads", "detach"], cancellation);
        Assert.True(gdb.StandardOutput.Contains("Thread 1", StringComparison.Ordinal) && gdb.StandardOutput.Contains("detached", StringComparison.Ordinal), gdb.Transcript);
        await shell.SeeAsync($"user process: debugger let go of app {App}");

        // Each line still does what it is for.
        Assert.Equal((true, "installed package-app 1.1.0"), await DeployTests.DeployAsync(deployPort, "package-app-1.1.0.dkpkg"));
        Assert.DoesNotContain("panic: ", qemu.OutputSoFar);
    }

    [Fact]
    public async Task DebugDoesNotRunWithoutItsLine()
    {
        var (qemu, _) = DeployTests.Start("x64");
        await using var running = qemu;
        var shell = new TypedShell(qemu, "x64");
        await shell.SeeAsync("user deploy: listening on dotos.deploy");
        // Longer than between two looks for the line.
        await Task.Delay(TimeSpan.FromSeconds(12), TestContext.Current.CancellationToken);
        Assert.Equal(0, qemu.CountLines("user debug: .*"));
    }

    [Theory]
    [InlineData("--debug-port")]
    [InlineData("--deploy-port")]
    public async Task APortHasToBeANumber(string option)
    {
        var run = await ExternalProcess.RunAsync("bash", [RepositoryLayout.RunScript, "--arch", "x64", option, "1,x=y"], RepositoryLayout.RepositoryRoot, StepTimeout,
            TestContext.Current.CancellationToken);
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains($"{option} must be a number", run.Transcript, StringComparison.Ordinal);
    }
}
