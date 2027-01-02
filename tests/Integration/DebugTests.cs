using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The Debug subsystem (#61) with a real GDB on the guest's virtio console: nothing about any app before the owner has said
/// yes at the trusted prompt, and nothing at all after a no; then attach, threads, registers, memory, stop, go on, breakpoints,
/// stepping and changing values (#195), and a fault reported before it ends the app. On x64 the owner's answer is typed on the machine's keyboard through QMP; on the
/// others, which have no keyboard driver yet, Init types it.
/// </summary>
public sealed class DebugTests
{
    private const string Prompt = "Let a debugger on this machine's debug port read, change and stop apps until it restarts\\?";
    private const string Statics = "debug_app_DotOS_Tests_DebugApp_Program::";
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(120);

    [Theory]
    [InlineData("x64", "$rip", "$rsp")]
    [InlineData("arm64", "$pc", "$sp")]
    [InlineData("riscv64", "$pc", "$sp")]
    public async Task GdbDebugsAnAppOnceTheOwnerAgrees(string arch, string pc, string sp)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var socket = Qmp.NewSocketPath();
        var port = FreeLoopbackPort();
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: [.. Console(port), .. Qmp.Arguments(socket)], scenario: "debug");
        await using var qmp = await Qmp.ConnectAsync(socket, StepTimeout, cancellation);
        Assert.True(await qemu.WaitForLineAsync("user debug: listening on virtio-console.0", StepTimeout, cancellation), $"{arch}: Debug never listened.");
        Assert.True(await qemu.WaitForLineAsync("user debug-app: waiting for a debugger", StepTimeout, cancellation), $"{arch}: debug-app never started.");

        // Before developer mode, and the question.
        var before = await Gdb(port, ["monitor apps", "attach 1", "monitor enable", "monitor enable"], cancellation);
        Assert.True(Count(before, "developer mode is off") == 1, $"{arch}: apps were listed too early.\n{before.Transcript}");
        Assert.True(before.Transcript.Contains("ttaching to", StringComparison.Ordinal) && before.Transcript.Contains("failed", StringComparison.Ordinal),
            $"{arch}: attaching was not refused.\n{before.Transcript}");
        Assert.True(Count(before, "the owner is being asked") >= 1, $"{arch}: the owner was not asked.\n{before.Transcript}");
        // For its first second the prompt takes no answer. On the others Init types one until it counts.
        await Task.Delay(TimeSpan.FromSeconds(1.5), cancellation);
        if (arch == "x64")
            await qmp.TypeAsync(["y", "ret"], cancellation);
        Assert.True(await qemu.WaitForLineAsync("user process: developer mode: on until restart", StepTimeout, cancellation), $"{arch}: developer mode never came on.");

        var listed = await Gdb(port, ["monitor enable", "monitor apps"], cancellation);
        var app = listed.Transcript.Split('\n').FirstOrDefault(line => line.TrimEnd().EndsWith("  debug-app", StringComparison.Ordinal))?.Trim().Split(' ')[0];
        Assert.True(app is not null, $"{arch}: debug-app is not listed.\n{listed.Transcript}");
        Assert.False(listed.Transcript.Contains("  process", StringComparison.Ordinal), $"{arch}: a subsystem is listed.\n{listed.Transcript}");

        await InterruptARunningApp(port, ulong.Parse(app), arch, cancellation);

        var program = RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, arch, "symbols", "debug-app"));
        var source = await File.ReadAllLinesAsync(Path.Combine(RepositoryLayout.RepositoryRoot, "tests", "UserPrograms", "DebugApp", "Program.cs"), cancellation);
        await StepAndChange(port, program, source, app, arch, cancellation);
        await EveryThreadStopsAtABreakpoint(port, program, source, app, arch, cancellation);
        var line = Array.FindIndex(source, text => text.Contains("return s_nothing.Value", StringComparison.Ordinal)) + 1;
        var gdb = await Gdb(port,
        [
            $"file {program}",                                 // #189: with it, GDB knows the methods and the lines
            $"attach {app}",
            "info threads",
            $"printf \"thread 1 pc %lx sp %lx\\n\", (unsigned long){pc}, (unsigned long){sp}",
            $"x/4xb {pc}",
            $"x/2xg {sp}",
            "x/xb 0",
            "thread 2",
            $"printf \"thread 2 pc %lx sp %lx\\n\", (unsigned long){pc}, (unsigned long){sp}",
            $"set variable {Statics}s_mustFault = 1",
            "continue",
            $"x/4xb {pc}",
            "info line *$pc",
            "continue",
        ], cancellation);
        var result = await qemu.WaitAsync(StepTimeout, cancellation);
        var both = $"{gdb.Transcript}\n{result.Transcript}";

        Assert.Matches(@"thread 1 pc [1-9a-f][0-9a-f]+ sp [1-9a-f][0-9a-f]+", gdb.StandardOutput);
        Assert.Matches(@"thread 2 pc [1-9a-f][0-9a-f]+ sp [1-9a-f][0-9a-f]+", gdb.StandardOutput);
        Assert.True(Count(gdb, "Cannot access memory at address 0x0") == 1, $"{arch}: only address 0 should be unreadable.\n{both}");
        Assert.True(gdb.StandardOutput.Contains("received signal SIGSEGV", StringComparison.Ordinal), $"{arch}: the fault was not reported.\n{both}");
        Assert.True(Regex.IsMatch(gdb.StandardOutput, $"Line {line} of \".*Program.cs\" .*Program__Main"), $"{arch}: the fault is not at line {line}.\n{both}");
        Assert.True(gdb.StandardOutput.Contains("Program terminated with signal SIGSEGV", StringComparison.Ordinal), $"{arch}: the app did not end by its fault.\n{both}");

        Assert.False(result.TimedOut, $"{arch}: the debug scenario did not finish.\n{both}");
        var lines = SerialOutput.Lines(result.StandardOutput);
        foreach (var expected in new[]
        {
            "user debug-app: was told to fault after passes",
            "user process: debugger opened app debug-app",
            "user init: debug: debug-app ended by its fault",
            "user init: debug: a lost debugger's app was ended, and nobody else may debug",
            "user init: restarted debug",
            "user debug: stopped",
            "init exited with status 0",
        })
        {
            Assert.True(SerialOutput.HasLine(lines, expected), $"{arch}: no line '{expected}'.\n{both}");
        }

        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{arch}: the kernel panicked.\n{both}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{both}");
    }

    // #195: stops at a line, goes into a method, out of it with a changed argument, and over the next line, with the other threads held.
    private static async Task StepAndChange(int port, string program, string[] source, string app, string arch, CancellationToken cancellation)
    {
        var call = LineOf(source, "s_last = Twice(value)");

        // GDB stops after what it takes for the method's beginning, which the first line may be part of.
        var inside = $"({LineOf(source, "s_began = value + 1")}|{LineOf(source, "return value + value")})";
        var gdb = await Gdb(port,
        [
            $"file {program}",
            $"attach {app}",
            $"break DebugApp/Program.cs:{call}",
            "continue",
            "printf \"at the call: %d\\n\", $_thread > 1",
            "delete",
            "set scheduler-locking on",
            "step",
            "info line *$pc",
            "set variable value = 50",
            "finish",
            "next",
            "next",
            "info line *$pc",
            $"printf \"the last is %d\\n\", {Statics}s_last",
            "set scheduler-locking off",
            "detach",
        ], cancellation);
        Assert.True(Regex.IsMatch(gdb.StandardOutput, $"hit Breakpoint 1, .*Program.cs:{call}"), $"{arch}: it did not stop at line {call}.\n{gdb.Transcript}");
        Assert.True(gdb.StandardOutput.Contains("at the call: 1", StringComparison.Ordinal), gdb.Transcript);
        Assert.True(Regex.IsMatch(gdb.StandardOutput, $"Line {inside} of \".*Program.cs\" .*Program__Twice"), $"{arch}: it did not step into the method.\n{gdb.Transcript}");
        Assert.True(Regex.IsMatch(gdb.StandardOutput, @"Value returned is \$\d+ = 100\b"), $"{arch}: the changed argument had no effect.\n{gdb.Transcript}");
        Assert.True(gdb.StandardOutput.Contains("the last is 100", StringComparison.Ordinal), $"{arch}: it did not step over the next line.\n{gdb.Transcript}");
    }

    /// <summary>GDB counts each thread that comes to the line, and the app each one that has gone by: none may go by uncounted.</summary>
    private static async Task EveryThreadStopsAtABreakpoint(int port, string program, string[] source, string app, string arch, CancellationToken cancellation)
    {
        const int hits = 100;
        const int workers = 3;
        var line = LineOf(source, "Interlocked.Add(ref s_passed");
        var gdb = await Gdb(port,
        [
            $"file {program}",
            $"attach {app}",
            $"set $before = {Statics}s_passed",
            $"break DebugApp/Program.cs:{line}",
            $"ignore 1 {hits - 1}",
            "continue",
            "info breakpoints",
            $"printf \"passed %d\\n\", {Statics}s_passed - $before",
            "detach",
            "shell sleep 1",
            $"attach {app}",
            $"printf \"after detach %d\\n\", {Statics}s_passed - $before",
            "detach",
        ], cancellation);
        Assert.True(gdb.StandardOutput.Contains($"breakpoint already hit {hits} times", StringComparison.Ordinal), $"{arch}: not {hits} hits.\n{gdb.Transcript}");
        var passed = Number(gdb, @"passed (\d+)");

        // Each may have been between the line and its count when the breakpoint came, or be there now.
        Assert.True(Math.Abs(passed - (hits - 1)) <= workers, $"{arch}: {passed} passes for {hits} hits.\n{gdb.Transcript}");
        Assert.True(Number(gdb, @"after detach (\d+)") > passed + workers, $"{arch}: the app did not go on without the breakpoint.\n{gdb.Transcript}");
    }

    private static int LineOf(string[] source, string text) => Array.FindIndex(source, line => line.Contains(text, StringComparison.Ordinal)) + 1;

    private static int Number(ProcessResult result, string pattern)
    {
        var found = Regex.Match(result.StandardOutput, pattern);
        Assert.True(found.Success, result.Transcript);
        return int.Parse(found.Groups[1].Value);
    }

    // By hand, because a GDB in batch mode cannot interrupt: attach, let it run, stop it with the interrupt byte, and let go.
    private static async Task InterruptARunningApp(int port, ulong app, string arch, CancellationToken cancellation)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, cancellation);
        var stream = client.GetStream();
        async Task<string> Ask(string packet, string expected)
        {
            await stream.WriteAsync(packet == "\x03" ? [3] : Encoding.ASCII.GetBytes($"${packet}#{(byte)packet.Sum(c => c):x2}"), cancellation);
            return await Until(expected);
        }

        async Task<string> Until(string expected)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            var text = "";
            var buffer = new byte[4096];
            while (!text.Contains(expected, StringComparison.Ordinal))
            {
                int read;
                try
                {
                    read = await stream.ReadAsync(buffer, limit.Token);
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    read = 0;
                }

                Assert.True(read > 0, $"{arch}: waited for '{expected}' and got '{text}'.");
                text += Encoding.Latin1.GetString(buffer, 0, read);
            }

            return text;
        }

        await Ask("qSupported", "PacketSize=");
        await Ask($"vAttach;{app:x}", "$T00thread:1;");
        await Ask("c", "+");
        await Task.Delay(500, cancellation);
        await Ask("\x03", "$T02thread:1;");
        await Ask("c", "+");
        await Task.Delay(500, cancellation);
        await Ask("\x03", "$T02thread:1;");
        await Ask("D", "$OK");
    }

    /// <summary>A no stands until the machine restarts: asking again does not bring the prompt back.</summary>
    [Fact]
    public async Task ANoIsFinal()
    {
        _ = RepositoryLayout.KernelImage("x64");
        var cancellation = TestContext.Current.CancellationToken;
        var socket = Qmp.NewSocketPath();
        var port = FreeLoopbackPort();
        await using var qemu = Qemu.StartTestImage("x64", qemuArguments: [.. Console(port), .. Qmp.Arguments(socket)], scenario: "debug");
        await using var qmp = await Qmp.ConnectAsync(socket, StepTimeout, cancellation);
        Assert.True(await qemu.WaitForLineAsync("user debug-app: waiting for a debugger", StepTimeout, cancellation), "debug-app never started.");
        var asked = await Gdb(port, ["monitor enable"], cancellation);
        Assert.True(Count(asked, "the owner is being asked") == 1, asked.Transcript);
        await qmp.TypeAsync(["n", "ret"], cancellation);
        Assert.True(await qemu.WaitForLineAsync("user process: developer mode: refused", StepTimeout, cancellation), "the no was not taken.");

        var after = await Gdb(port, ["monitor enable", "monitor enable", "monitor apps", "attach 1"], cancellation);
        Assert.True(Count(after, "developer mode was refused") == 2, after.Transcript);
        Assert.True(Count(after, "developer mode is off") == 1, after.Transcript);
        Assert.DoesNotContain("debug-app", after.Transcript);
        Assert.False(await qemu.WaitForLineAsync(".*" + Prompt + ".*" + Prompt + ".*", TimeSpan.FromSeconds(1), cancellation));
    }

    // A virtio console whose far end is a socket GDB connects to.
    private static string[] Console(int port) =>
    [
        "-chardev", $"socket,id=dkgdb,host=127.0.0.1,port={port},server=on,wait=off",
        "-device", "virtio-serial-pci,disable-legacy=on", "-device", "virtconsole,chardev=dkgdb",
    ];

    private static Task<ProcessResult> Gdb(int port, string[] commands, CancellationToken cancellation) =>
        ExternalProcess.RunAsync("gdb-multiarch",
            ["-q", "-nx", "-batch", "-ex", "set pagination off", "-ex", "set confirm off", "-ex", "set auto-connect-native-target off", "-ex", "set remotetimeout 30",
                "-ex", $"target extended-remote 127.0.0.1:{port}", .. commands.SelectMany(command => new[] { "-ex", command })],
            RepositoryLayout.RepositoryRoot, StepTimeout, cancellation);

    private static int Count(ProcessResult result, string text) => result.Transcript.Split(text).Length - 1;

    private static int FreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
