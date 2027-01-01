using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// <c>build/debug.sh</c> as the debugger of an editor (#192): one start boots the kernel paused and stops at a line of C#, and QEMU ends with the session, however that ends.
/// </summary>
public sealed class KernelDebugAdapterTests
{
    private const string SourceFile = "KernelMain.cs";
    private const string GreetingCall = "KernelLog.WriteLine(\"Hello from C#\");";

    // It has a string among its arguments, which the printers show as one.
    private const string LogWrite = "DotKernel_Kernel_DotKernel_Core_Debug_KernelLog__Write";
    private static readonly TimeSpan Timeout = Qemu.BootTimeout + TimeSpan.FromSeconds(60);

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ASessionStopsAtALineShowsTheStackAndSteps(string arch)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(Timeout);
        var cancellationToken = limit.Token;
        var source = RepositoryLayout.KernelSource(Path.Combine("Core", SourceFile));
        var line = Array.FindIndex(await File.ReadAllLinesAsync(source, cancellationToken), each => each.Contains(GreetingCall, StringComparison.Ordinal)) + 1;
        Assert.True(line > 0, $"The greeting is not in {source}.");
        var port = FreeLoopbackPort();

        await using var adapter = Start(arch, port);
        var attached = await BeginAsync(adapter, arch, port, cancellationToken);
        // GDB can say where they are only once it has the program.
        await adapter.RequestAsync("setBreakpoints", new JsonObject
        {
            ["source"] = new JsonObject { ["name"] = SourceFile, ["path"] = source },
            ["breakpoints"] = new JsonArray(new JsonObject { ["line"] = line }),
        }, cancellationToken);
        await adapter.RequestAsync("configurationDone", null, cancellationToken);
        await adapter.AnswerAsync(attached, cancellationToken);

        // Where QEMU waits, and then the line.
        var thread = await StopAsync(adapter, cancellationToken);
        await adapter.RequestAsync("continue", new JsonObject { ["threadId"] = thread }, cancellationToken);
        thread = await StopAsync(adapter, cancellationToken);
        var top = await TopFrameAsync(adapter, thread, cancellationToken);
        Assert.True((int?)top["line"] == line && (string?)top["source"]!["path"] == source, $"{arch}: it did not stop at {source}:{line}.\n{adapter.Transcript}");

        await adapter.RequestAsync("next", new JsonObject { ["threadId"] = thread }, cancellationToken);
        thread = await StopAsync(adapter, cancellationToken);
        top = await TopFrameAsync(adapter, thread, cancellationToken);
        Assert.True((int?)top["line"] > line && (string?)top["source"]!["name"] == SourceFile, $"{arch}: a step did not go to a later line.\n{adapter.Transcript}");

        // An argument, which is a string and looks like one.
        await adapter.RequestAsync("setFunctionBreakpoints", new JsonObject { ["breakpoints"] = new JsonArray(new JsonObject { ["name"] = LogWrite }) }, cancellationToken);
        await adapter.RequestAsync("continue", new JsonObject { ["threadId"] = thread }, cancellationToken);
        thread = await StopAsync(adapter, cancellationToken);
        top = await TopFrameAsync(adapter, thread, cancellationToken);
        var scopes = await adapter.RequestAsync("scopes", new JsonObject { ["frameId"] = (int)top["id"]! }, cancellationToken);
        var arguments = scopes!["scopes"]!.AsArray().Single(each => (string?)each!["name"] == "Arguments")!;
        var variables = await adapter.RequestAsync("variables", new JsonObject { ["variablesReference"] = (int)arguments["variablesReference"]! }, cancellationToken);
        Assert.True(variables!["variables"]!.AsArray().Any(each => (string?)each!["name"] == "text" && ((string?)each["value"])!.StartsWith('"')), $"{arch}: no string among the arguments.\n{adapter.Transcript}");

        await adapter.RequestAsync("setFunctionBreakpoints", new JsonObject { ["breakpoints"] = new JsonArray() }, cancellationToken);
        await adapter.RequestAsync("continue", new JsonObject { ["threadId"] = thread }, cancellationToken);
        await adapter.RequestAsync("pause", new JsonObject { ["threadId"] = thread }, cancellationToken);
        await StopAsync(adapter, cancellationToken);

        await DisconnectAsync(adapter, arch, cancellationToken);
        await AssertNobodyListensAsync(arch, port, cancellationToken);
    }

    [Fact]
    public async Task AQemuThatWaitedGoesOnAfterTheSession()
    {
        const string arch = "x64";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(Timeout);
        var port = FreeLoopbackPort();
        await using var qemu = Qemu.StartTestImage(arch, port);
        await using var adapter = DapClient.Start(DebugScript, ["--arch", arch, "--gdb-port", $"{port}", "--attach", "--", "-i", "dap"], RepositoryLayout.RepositoryRoot);
        var attached = await BeginAsync(adapter, arch, port, limit.Token);
        await adapter.RequestAsync("configurationDone", null, limit.Token);
        await adapter.AnswerAsync(attached, limit.Token);
        await StopAsync(adapter, limit.Token);
        await DisconnectAsync(adapter, arch, limit.Token);

        var result = await qemu.WaitAsync(Timeout, limit.Token);
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, result.Transcript);
    }

    [Fact]
    public async Task QemuEndsWithAnEditorThatIsGone()
    {
        const string arch = "x64";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(Timeout);
        var port = FreeLoopbackPort();
        await using var adapter = Start(arch, port);
        var attached = await BeginAsync(adapter, arch, port, limit.Token);
        await adapter.RequestAsync("configurationDone", null, limit.Token);
        await adapter.AnswerAsync(attached, limit.Token);

        adapter.HangUp();
        Assert.True(await adapter.EndsAsync(limit.Token), $"The adapter goes on.\n{adapter.Transcript}");
        await AssertNobodyListensAsync(arch, port, limit.Token);
    }

    [Fact]
    public async Task APortInUseIsNotDebugged()
    {
        using var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        var port = ((IPEndPoint)other.LocalEndpoint).Port;
        var result = await ExternalProcess.RunAsync(DebugScript, ["--arch", "x64", "--gdb-port", $"{port}", "--", "-i", "dap"], RepositoryLayout.RepositoryRoot, Timeout,
            TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode is not (0 or null) && result.StandardOutput.Length == 0 && result.StandardError.Contains($"port {port}", StringComparison.Ordinal), result.Transcript);
        Assert.False(other.Pending(), "Somebody connected to it.");
    }

    // What Microsoft's C/C++ extension does, in the words that it has for GDB.
    [Fact]
    public async Task GdbsMachineInterfaceWorksToo()
    {
        const string arch = "x64";
        var kernel = RepositoryLayout.KernelImage(arch);
        var port = FreeLoopbackPort();
        await using var gdb = ExternalProcess.Start(DebugScript, ["--interpreter=mi", "--arch", arch, "--test", "--gdb-port", $"{port}"], RepositoryLayout.RepositoryRoot,
            keepStandardInputOpen: true);
        await gdb.WriteInputAsync($"0-enable-pretty-printing\n1-file-exec-and-symbols {kernel}\n2-target-select remote 127.0.0.1:{port}\n");
        await SeeAsync("2\\^connected.*");
        await gdb.WriteInputAsync($"3-break-insert {LogWrite}\n4-exec-continue\n");
        await SeeAsync("\\*stopped,reason=\"breakpoint-hit\".*");
        await gdb.WriteInputAsync("6-stack-list-arguments --all-values 0 0\n");
        await SeeAsync("6\\^done,stack-args=.*name=\"text\",value=\"\\\\\".*");
        // It stops the kernel with a signal to what it started, which is the script.
        await gdb.WriteInputAsync("7-break-delete\n8-exec-continue\n");
        await SeeAsync("8\\^running.*");
        await ExternalProcess.RunAsync("kill", ["-INT", $"{gdb.ProcessId}"], RepositoryLayout.RepositoryRoot, Timeout, TestContext.Current.CancellationToken);
        await SeeAsync("\\*stopped,reason=\"signal-received\".*");
        await gdb.WriteInputAsync("9-gdb-exit\n");
        var result = await gdb.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, result.Transcript);
        await AssertNobodyListensAsync(arch, port, TestContext.Current.CancellationToken);

        async Task SeeAsync(string pattern) =>
            Assert.True(await gdb.WaitForLineAsync(pattern, Timeout, TestContext.Current.CancellationToken), $"no {pattern}\n{gdb.OutputSoFar}");
    }

    private static string DebugScript => Path.Combine(RepositoryLayout.RepositoryRoot, "build", "debug.sh");

    private static DapClient Start(string arch, int port)
    {
        _ = RepositoryLayout.KernelImage(arch);
        return DapClient.Start(DebugScript, ["--arch", arch, "--test", "--gdb-port", $"{port}", "--", "-i", "dap"], RepositoryLayout.RepositoryRoot);
    }

    // As VS Code begins: the answer to `attach`, whose number this returns, comes only after the configuration is done.
    private static async Task<int> BeginAsync(DapClient adapter, string arch, int port, CancellationToken cancellationToken)
    {
        await adapter.RequestAsync("initialize", new JsonObject { ["adapterID"] = "dotos-kernel", ["linesStartAt1"] = true, ["columnsStartAt1"] = true, ["pathFormat"] = "path" }, cancellationToken);
        var attached = await adapter.SendAsync("attach", new JsonObject
        {
            ["type"] = "dotos-kernel", ["request"] = "attach", ["arch"] = arch, ["port"] = port,
            ["program"] = RepositoryLayout.KernelImage(arch), ["target"] = $"127.0.0.1:{port}",
        }, cancellationToken);
        await adapter.EventAsync("initialized", cancellationToken);
        return attached;
    }

    private static async Task DisconnectAsync(DapClient adapter, string arch, CancellationToken cancellationToken)
    {
        await adapter.SendAsync("disconnect", new JsonObject { ["terminateDebuggee"] = false }, cancellationToken);
        Assert.True(await adapter.EndsAsync(cancellationToken), $"{arch}: the adapter goes on.\n{adapter.Transcript}");
    }

    private static async Task<int> StopAsync(DapClient adapter, CancellationToken cancellationToken) => (int)(await adapter.EventAsync("stopped", cancellationToken))!["threadId"]!;

    private static async Task<JsonNode> TopFrameAsync(DapClient adapter, int thread, CancellationToken cancellationToken) =>
        (await adapter.RequestAsync("stackTrace", new JsonObject { ["threadId"] = thread, ["levels"] = 1 }, cancellationToken))!["stackFrames"]![0]!;

    // QEMU has a moment to end after GDB.
    private static async Task AssertNobodyListensAsync(string arch, int port, CancellationToken cancellationToken)
    {
        for (var i = 0; i < 50; i++)
        {
            try
            {
                using var probe = new TcpListener(IPAddress.Loopback, port);
                probe.Start();
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
            }
        }

        Assert.Fail($"{arch}: QEMU still listens on port {port}.");
    }

    private static int FreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
