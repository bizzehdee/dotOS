using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// Programs on page tables without the kernel (#113), which x64 CPUs that Meltdown affects get. QEMU's emulator plays one: an Intel
/// CPU without RDCL_NO. What it cannot show is whether an attack fails, and it has no PCIDs.
/// </summary>
public sealed class IsolationTests
{
    private static readonly string[] OldIntel = ["-cpu", "max,vendor=GenuineIntel", "-smp", "4"];

    // The entry code with its stubs is 2 or 3 pages, the IDT 1, the boot CPU's three IST stacks 12, and each of 4 CPUs has a block of 3.
    [Fact]
    public async Task AProgramsPageTablesHaveNextToNothingOfTheKernel()
    {
        var (lines, result) = await BootAsync("program-tables");
        Assert.True(SerialOutput.HasLine(lines, "speculation: Meltdown: programs run on page tables without the kernel \\(no RDCL_NO\\)"),
            $"isolation is not on.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "program-tables: of the kernel's image 2[5-8] pages, of its stacks 36, of its devices 0, of memory other than each CPU's own page 0"),
            $"a program's page tables have more, or less, than they should.\n{result.Transcript}");
        Assert.Equal(Qemu.SuccessExitCode, result.ExitCode);
    }

    /// <summary>What goes in and out of user mode in every way there is: traps, system calls, faults, switches, IPC, ports, CPUs that go and come back.</summary>
    [Theory]
    [InlineData("user-threads", "user-threads: free frames equal after both rounds, ASIDs available [0-9]+")]
    [InlineData("user-faults", "user-faults: 8 processes killed with the expected cause, kernel still running, free frames equal after both rounds")]
    [InlineData("user-syscalls", "user-syscalls: 0 registers changed across a syscall, exit code 42")]
    [InlineData("ipc-pingpong", "ipc-pingpong: [0-9]+ ns per Call/ReplyRecv round trip over [0-9]+ round trips")]
    [InlineData("user-kill-storm", "")]
    [InlineData("user-memory", "")]
    [InlineData("user-suspend", "")]
    [InlineData("user-quota", "")]
    [InlineData("user-ioports", "")]
    [InlineData("cpu-hot-plug", "")]
    public async Task TheKernelWorksAsBefore(string scenario, string line)
    {
        var (lines, result) = await BootAsync(scenario);
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{scenario}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
        if (line.Length > 0)
            Assert.True(SerialOutput.HasLine(lines, line), $"{scenario}: no line '{line}'.\n{result.Transcript}");
    }

    /// <summary>A double fault comes on an IST stack, whatever page tables were in use.</summary>
    [Fact]
    public async Task AStackOverflowIsStillReported()
    {
        var (lines, result) = await BootAsync("stack-overflow");
        Assert.True(SerialOutput.HasLine(lines, "panic: kernel stack overflow"), $"no report.\n{result.Transcript}");
    }

    private static async Task<(IReadOnlyList<string> Lines, ProcessResult Result)> BootAsync(string scenario)
    {
        _ = RepositoryLayout.KernelImage("x64");
        await using var qemu = Qemu.StartTestImage("x64", qemuArguments: OldIntel, scenario: scenario);
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{scenario} did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        return (SerialOutput.Lines(result.StandardOutput), result);
    }
}
