using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary><c>dk logs</c> (#207) against a running system: what was logged and what is, after the owner's yes only.</summary>
public sealed class SystemLogTests
{
    private const string Question = "Let a debugger on this machine's debug port read all logs, and start, read, change and stop apps until it restarts?";
    private static readonly string Dk = Path.Combine(RepositoryLayout.RepositoryRoot, "tools", "Dk", "bin", "Release", "net11.0", "dk.dll");
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(120);

    private static readonly TimeSpan BetweenAnswers = TimeSpan.FromSeconds(4);

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task PastAndNewEventsAreRead(string arch)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var (qemu, shell, port) = await StartAsync(arch);
        await using var running = qemu;
        await using var first = Logs(port);
        var past = await AnsweredAsync(first, qemu, "y\r");
        Assert.True(past.ExitCode == 0, $"{arch}: {past.Transcript}\n{qemu.OutputSoFar}");
        // One that the kernel said before there was a log, one of a service, and the audit record of the yes.
        foreach (var expected in new[] { "info +kernel: Hello from C#", "info +kernel: user process: serving", "audit +audit: system.process: developer mode: on until restart" })
            Assert.True(SerialOutput.HasLine(SerialOutput.Lines(past.StandardOutput), "\\[ *[0-9]+\\.[0-9]{6}\\] " + expected), $"{arch}: no '{expected}'.\n{past.Transcript}");

        // Only an app's, and only what comes from now on or came before: there is none yet.
        await using (var following = Logs(port, "--follow", "--component", "app.log-app", "--level", "info"))
        {
            await qemu.WriteInputAsync("run log-app\r");
            Assert.True(await following.WaitForLineAsync("\\[ *[0-9]+\\.[0-9]{6}\\] info +app\\.log-app: greeting is hello", StepTimeout, cancellation), $"{arch}: {following.OutputSoFar}\n{qemu.OutputSoFar}");
            Assert.DoesNotContain("system.", following.OutputSoFar, StringComparison.Ordinal);
        }

        // That one was ended in the middle. The system goes on, and the next one has all of it again, without a question.
        await shell.AskAsync("echo-nothing", ".*no such command or app.*");
        await using var last = Logs(port, "--component", "app");
        var again = await last.WaitAsync(StepTimeout, cancellation);
        Assert.True(again.ExitCode == 0 && again.StandardOutput.Contains("app.log-app: greeting is hello", StringComparison.Ordinal), $"{arch}: {again.Transcript}\n{qemu.OutputSoFar}");
        Assert.DoesNotContain("panic: ", qemu.OutputSoFar);
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ANoKeepsTheLogs(string arch)
    {
        var (qemu, _, port) = await StartAsync(arch);
        await using var running = qemu;
        await using var logs = Logs(port);
        var result = await AnsweredAsync(logs, qemu, "n\r");
        Assert.True(result.ExitCode == 2 && result.StandardOutput.Trim().Length == 0 && result.StandardError.Contains("did not allow", StringComparison.Ordinal), $"{arch}: {result.Transcript}");
    }

    private static async Task<(ExternalProcess Qemu, TypedShell Shell, int Port)> StartAsync(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var port = DebugTests.FreeLoopbackPort();
        var qemu = Qemu.StartTestImage(arch, scenario: "shell", interactive: true, debugPort: port);
        var shell = new TypedShell(qemu, arch);
        await shell.SeeAsync("user init: the system is up");
        await shell.SeeAsync("user debug: listening on dotos.debug");
        return (qemu, shell, port);
    }

    private static ExternalProcess Logs(int port, params string[] more) => ExternalProcess.Start("dotnet", [Dk, "logs", "--port", $"{port}", .. more], RepositoryLayout.RepositoryRoot);

    // The question's line comes with its answer, and in its first second it takes none: this one is given until the logs are there or refused.
    private static async Task<ProcessResult> AnsweredAsync(ExternalProcess logs, ExternalProcess qemu, string answer)
    {
        var reading = logs.WaitAsync(StepTimeout, TestContext.Current.CancellationToken);
        while (await Task.WhenAny(reading, Task.Delay(BetweenAnswers, TestContext.Current.CancellationToken)) != reading)
            await qemu.WriteInputAsync(answer);
        Assert.True(qemu.OutputSoFar.Contains(Question, StringComparison.Ordinal), $"{(await reading).Transcript}\n{qemu.OutputSoFar}");
        return await reading;
    }
}
