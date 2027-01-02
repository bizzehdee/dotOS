using System.Text.Json.Nodes;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// <c>dk debug</c> (#197) as a person starts it, up to GDB at a line of the running app, and with GDB's debug adapter at its standard input and output. The
/// owner's answer comes from the machine alone: typed on its keyboard on x64, and by Init on the others, as in <see cref="DebugTests"/>.
/// </summary>
public sealed class DkDebugTests
{
    private const string App = "debug-app";
    private static readonly string Dk = Path.Combine(RepositoryLayout.RepositoryRoot, "tools", "Dk", "bin", "Release", "net11.0", "dk.dll");
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(120);

    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task ItEndsInGdbAtALineOfTheApp(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var socket = Qmp.NewSocketPath();
        var port = DebugTests.FreeLoopbackPort();
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: Qmp.Arguments(socket), scenario: "debug", debugPort: port);
        await using var qmp = await Qmp.ConnectAsync(socket, StepTimeout, cancellation);
        Assert.True(await qemu.WaitForLineAsync("user debug: listening on dotos.debug", StepTimeout, cancellation), $"{arch}: Debug never listened.");
        Assert.True(await qemu.WaitForLineAsync($"user {App}: waiting for a debugger", StepTimeout, cancellation), $"{arch}: {App} never started.");

        var source = await File.ReadAllLinesAsync(Path.Combine(RepositoryLayout.RepositoryRoot, "tests", "UserPrograms", "DebugApp", "Program.cs"), cancellation);
        var line = DebugTests.LineOf(source, "s_last = Twice(value)");
        var debugging = RunAsync(port, App, ["-nx", "-batch", "-ex", "set pagination off", "-ex", $"break DebugApp/Program.cs:{line}", "-ex", "continue", "-ex", "delete", "-ex", "detach"], cancellation);
        if (arch == "x64")
        {
            // dk asks, and then only waits: without the key nothing goes on.
            await Task.Delay(TimeSpan.FromSeconds(5), cancellation);
            Assert.False(debugging.IsCompleted);
            Assert.Equal(0, qemu.CountLines("user process: developer mode: on until restart"));
            await qmp.TypeAsync(["y", "ret"], cancellation);
        }

        var gdb = await debugging;
        Assert.True(gdb.StandardOutput.Contains($"Program.cs:{line}", StringComparison.Ordinal) && gdb.StandardOutput.Contains("hit Breakpoint 1", StringComparison.Ordinal),
            $"{arch}: GDB did not come to line {line}.\n{gdb.Transcript}\n{qemu.OutputSoFar}");
        Assert.Contains("detached", gdb.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("answer there", gdb.StandardError, StringComparison.Ordinal);

        var unknown = await RunAsync(port, "no-such-app", [], cancellation);
        Assert.True(unknown.ExitCode == 2 && unknown.StandardError.Contains($"these do: {App}", StringComparison.Ordinal), unknown.Transcript);
        var wrong = Path.Combine(RepositoryLayout.OutDirectory, arch, "symbols", "shell");
        var other = await RunAsync(port, App, [], cancellation, "--program", wrong);
        Assert.True(other.ExitCode == 2 && other.StandardError.Contains($"is not what runs as {App}", StringComparison.Ordinal), other.Transcript);
        if (arch == "x64")
            await AnAdapterTakesOver(port, line, cancellation);
        Assert.DoesNotContain("panic: ", qemu.OutputSoFar);
    }

    [Fact]
    public async Task AMachineWithoutTheLineIsReported()
    {
        var port = DebugTests.FreeLoopbackPort();
        var run = await RunAsync(port, App, [], TestContext.Current.CancellationToken);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains($"no machine has its debug line on port {port}", run.StandardError, StringComparison.Ordinal);
    }

    // As an editor does it: dk in the place of the debugger, and only the protocol on its standard output, which DapClient insists on.
    private static async Task AnAdapterTakesOver(int port, int line, CancellationToken cancellation)
    {
        await using var editor = DapClient.Start("dotnet", [Dk, "--root", RepositoryLayout.RepositoryRoot, "debug", App, "--port", port.ToString(), "--", "-nx", "-i", "dap"],
            RepositoryLayout.RepositoryRoot);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(StepTimeout);
        await editor.RequestAsync("initialize", new JsonObject { ["adapterID"] = "gdb", ["linesStartAt1"] = true }, limit.Token);
        var attached = await editor.SendAsync("attach", new JsonObject { ["target"] = $"127.0.0.1:{port}" }, limit.Token);
        await editor.EventAsync("initialized", limit.Token);
        await editor.RequestAsync("setBreakpoints", new JsonObject
        {
            ["source"] = new JsonObject { ["path"] = Path.Combine(RepositoryLayout.RepositoryRoot, "tests", "UserPrograms", "DebugApp", "Program.cs") },
            ["breakpoints"] = new JsonArray(new JsonObject { ["line"] = line }),
        }, limit.Token);
        await editor.RequestAsync("configurationDone", null, limit.Token);
        await editor.AnswerAsync(attached, limit.Token);
        var stopped = await editor.EventAsync("stopped", limit.Token);
        while ((string?)stopped!["reason"] != "breakpoint")
        {
            await editor.RequestAsync("continue", new JsonObject { ["threadId"] = (int?)stopped["threadId"] ?? 1 }, limit.Token);
            stopped = await editor.EventAsync("stopped", limit.Token);
        }

        var trace = await editor.RequestAsync("stackTrace", new JsonObject { ["threadId"] = (int)stopped["threadId"]!, ["levels"] = 1 }, limit.Token);
        Assert.Equal(line, (int?)trace!["stackFrames"]![0]!["line"]);
        await editor.RequestAsync("disconnect", new JsonObject { ["terminateDebuggee"] = false }, limit.Token);
        Assert.True(await editor.EndsAsync(cancellation), editor.Transcript);
    }

    private static Task<ProcessResult> RunAsync(int port, string app, string[] gdb, CancellationToken cancellation, params string[] options) =>
        ExternalProcess.RunAsync("dotnet", [Dk, "--root", RepositoryLayout.RepositoryRoot, "debug", app, "--port", port.ToString(), .. options, .. gdb.Length == 0 ? [] : (string[])["--", .. gdb]],
            RepositoryLayout.RepositoryRoot, StepTimeout, cancellation);
}
