using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// A service debugged from outside the machine (#205), through QEMU and <c>tools/gdb/programs.py</c>. That of a driver made from the template is
/// <see cref="SdkTests.ADriverIsDebuggedWithOneStart"/>.
/// </summary>
public sealed class ProgramDebuggingTests
{
    private static readonly TimeSpan Timeout = Qemu.BootTimeout + TimeSpan.FromSeconds(120);
    private static readonly string DebugScript = Path.Combine(RepositoryLayout.RepositoryRoot, "build", "debug.sh");

    /// <summary>In this scenario Init ends Name as a crash would, and starts it again. Nothing else stops GDB in between.</summary>
    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task AServiceStopsAtALineEachTimeThatItStarts(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        _ = RepositoryLayout.ScenarioDiskImage("supervision");
        var source = Path.Combine(RepositoryLayout.RepositoryRoot, "src", "User", "Subsystems", "Name", "Program.cs");
        var line = Array.FindIndex(await File.ReadAllLinesAsync(source, TestContext.Current.CancellationToken), each => each.Contains("IpcServer.Serve(", StringComparison.Ordinal)) + 1;
        Assert.True(line > 0, $"Name serves nothing in {source}.");
        var port = DebugTests.FreeLoopbackPort();
        var result = await ExternalProcess.RunAsync(DebugScript,
            ["--arch", arch, "--scenario", "supervision", "--gdb-port", $"{port}", "--program", "name", "--", "-nx", "-batch", "-ex", "set pagination off", "-ex", "set confirm off", "-ex", "file " + RepositoryLayout.KernelImage(arch),
                "-ex", $"break Name/Program.cs:{line}", "-ex", $"target remote 127.0.0.1:{port}", "-ex", "echo first\\n", "-ex", "continue", "-ex", "backtrace 1", "-ex", "print/x $pc", "-ex", "set debug remote 1", "-ex", "stepi", "-ex", "set debug remote 0",
                "-ex", "echo second\\n", "-ex", "continue", "-ex", "backtrace 1", "-ex", "print/x $pc", "-ex", "info breakpoints", "-ex", "kill"],
            RepositoryLayout.RepositoryRoot, Timeout, TestContext.Current.CancellationToken);
        var parts = result.StandardOutput.Split("first\n")[^1].Split("second\n");
        Assert.True(parts.Length == 2, result.Transcript);
        foreach (var part in parts)
            Assert.True(part.Contains($"Breakpoint 1, Main () at {source}:{line}", StringComparison.Ordinal), $"{arch}: it did not stop at line {line}.\n{result.Transcript}");
        Assert.True(parts[1].Contains("already hit 2 times", StringComparison.Ordinal), $"{arch}: GDB counts other hits than the two.\n{result.Transcript}");
        // QEMU steps, and not GDB with a breakpoint of its own, for which it takes out all others for a while: a program that started then would be missed.
        Assert.Contains("$vCont;s", result.Transcript, StringComparison.Ordinal);
        // Another start, at another address.
        Assert.NotEqual(Address(parts[0]), Address(parts[1]));
        Assert.DoesNotContain("dotos-program:", result.StandardError, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("no-such-program", "there is no program no-such-program")]
    [InlineData("../name", "cannot be the name of a program")]
    [InlineData("name=/dev/null/x", "is missing")]
    public async Task AProgramThatIsNotThereIsReported(string program, string problem)
    {
        _ = RepositoryLayout.KernelImage("x64");
        var result = await ExternalProcess.RunAsync(DebugScript, ["--arch", "x64", "--program", program], RepositoryLayout.RepositoryRoot, Timeout, TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode is not (0 or null) && result.StandardError.Contains(problem, StringComparison.Ordinal), result.Transcript);
    }

    private static string Address(string output) => output.Split("$", 2)[1].Split("= ", 2)[1].Split('\n')[0].Trim();
}
