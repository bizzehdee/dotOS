using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>GDB can stop on a C# source line in the booted kernel and step to the next one (plan section 16).</summary>
public sealed partial class GdbSourceSteppingTests
{
    private const string SourceFile = "KernelMain.cs";
    private const string GreetingCall = "KernelLog.WriteLine(\"Hello from C#\");";
    private const string LogWrite = "DotKernel_Kernel_DotKernel_Core_Debug_KernelLog__Write";
    private static readonly TimeSpan ConnectRetryDelay = TimeSpan.FromMilliseconds(250);

    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task GdbStopsOnTheGreetingLineAndStepsToALaterLine(string arch)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var kernel = RepositoryLayout.KernelImage(arch);
        var greetingLine = LineContaining(RepositoryLayout.KernelSource(Path.Combine("Core", SourceFile)), GreetingCall);
        var port = FreeLoopbackPort();

        await using var qemu = Qemu.StartTestImage(arch, port);
        var gdb = await RunGdbAsync(kernel, port, greetingLine, cancellationToken);

        var stops = StopLine().Matches(gdb.StandardOutput).Select(match => int.Parse(match.Groups["line"].Value)).ToList();
        Assert.True(stops.Count >= 2, $"{arch}: GDB reported fewer than two stops in {SourceFile}.\n{gdb.Transcript}");
        Assert.True(stops[0] == greetingLine, $"{arch}: GDB stopped at {SourceFile}:{stops[0]}, not at the greeting on line {greetingLine}.\n{gdb.Transcript}");
        Assert.True(stops[1] > greetingLine, $"{arch}: 'next' went to {SourceFile}:{stops[1]}, not to a later line.\n{gdb.Transcript}");
        // #191: what comes to the log next, as a text of C#'s and not as a length and a character.
        Assert.True(Regex.IsMatch(gdb.StandardOutput, "^text = \"[^\"]+\"", RegexOptions.Multiline), $"{arch}: GDB does not show a string.\n{gdb.Transcript}");
    }

    // QEMU opens the gdbstub shortly after starting; GDB is retried while the connection is refused, rather
    // than probing the port, because a probe connection is itself a debugger attaching.
    private static async Task<ProcessResult> RunGdbAsync(string kernel, int port, int line, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + Qemu.BootTimeout;
        while (true)
        {
            var result = await ExternalProcess.RunAsync(GdbExecutable(), [
                "-q", "-nx", "-batch", kernel,
                "-ex", "set pagination off",
                "-ex", "set confirm off",
                "-ex", $"target remote 127.0.0.1:{port}",
                "-ex", $"break {SourceFile}:{line}",
                "-ex", "continue",
                "-ex", "frame",
                "-ex", "next",
                "-ex", "frame",
                "-ex", "source " + Path.Combine("tools", "gdb", "dotos.py"),
                "-ex", $"break {LogWrite}",
                "-ex", "continue",
                "-ex", "info args",
                "-ex", "kill",
            ], RepositoryLayout.RepositoryRoot, deadline - DateTime.UtcNow, cancellationToken);

            if (!result.StandardError.Contains("Connection refused", StringComparison.Ordinal) || DateTime.UtcNow >= deadline)
                return result;
            await Task.Delay(ConnectRetryDelay, cancellationToken);
        }
    }

    // gdb-multiarch debugs any architecture; a plain gdb only the host's own.
    private static string GdbExecutable() => OnPath("gdb-multiarch") ? "gdb-multiarch" : "gdb";

    private static bool OnPath(string executable) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(directory => directory.Length > 0)
            .Any(directory => File.Exists(Path.Combine(directory, executable)) || File.Exists(Path.Combine(directory, executable + ".exe")));

    private static int LineContaining(string path, string text)
    {
        var lines = File.ReadAllLines(path);
        var index = Array.FindIndex(lines, line => line.Contains(text, StringComparison.Ordinal));
        if (index < 0)
            throw new InvalidOperationException($"'{text}' is not in {path}.");
        return index + 1;
    }

    private static int FreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    // GDB's frame line: "#0  <function> (<args>) at <path>/KernelMain.cs:<line>".
    [GeneratedRegex(@"^#0\s.* at \S*KernelMain\.cs:(?<line>\d+)\s*$", RegexOptions.Multiline)]
    private static partial Regex StopLine();
}
