using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// User address spaces and user threads (src/Kernel/Core/Boot/UserScenarios.cs, #29): two address spaces with four
/// user threads each, preempted and moved between CPUs, keep their registers, their own TLS register and their own
/// pages, and give back every frame and ASID once destroyed; syscalls (#28) keep the caller's registers and check every
/// argument; and a fault in user mode, a read of kernel memory included, kills only its process (#31).
/// </summary>
public sealed class UserTests
{
    private static readonly string[] FourCpus = ["-smp", "4"];

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task UserThreadsKeepTheirStateAndAddressSpacesStayApart(string arch)
    {
        var (lines, result) = await BootAsync(arch, "user-threads");

        Assert.True(SerialOutput.HasLine(lines,
                "user-threads: 2 address spaces, 8 threads, lowest count [1-9][0-9]*, extra CPUs run on [0-9]+, TLS and registers kept, spaces isolated"),
            $"{arch}: the user threads did not all keep their state.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user-threads: free frames equal after both rounds, ASIDs available [0-9]+"),
            $"{arch}: destroying the address spaces did not give everything back.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AUserFaultKillsOnlyItsProcess(string arch)
    {
        var (lines, result) = await BootAsync(arch, "user-faults");

        // A read of a kernel address is refused like any other user fault: the process dies, the kernel does not.
        Assert.True(SerialOutput.HasLine(lines, "process [0-9]+ \\(read-kernel\\) killed by a fault in thread read-kernel"),
            $"{arch}: reading kernel memory did not kill the process.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "  access: read of 0xffffffff[0-9a-f]{8}, permission denied"),
            $"{arch}: the kernel read was not refused for permission.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines,
                "user-faults: 8 processes killed with the expected cause, kernel still running, free frames equal after both rounds"),
            $"{arch}: a fault was not handled as expected.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task SyscallsKeepTheCallersRegistersAndCheckEveryArgument(string arch)
    {
        var (lines, result) = await BootAsync(arch, "user-syscalls");

        Assert.True(SerialOutput.HasLine(lines, "user-syscalls: 0 registers changed across a syscall, exit code 42"),
            $"{arch}: a syscall changed a register.\n{result.Transcript}");

        // In C# since #114 (kernel-tests SyscallStatusTests): DebugPrint Ok; an unknown and an out-of-range number
        // InvalidSyscall; MemClone NotImplemented; a kernel, a null and an unmapped pointer InvalidAddress; too long
        // InvalidArgument.
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: hello from user mode"), $"{arch}: DebugPrint printed nothing.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: syscalls: statuses 0 1 1 2 4 4 4 3"),
            $"{arch}: a call returned the wrong status.\n{result.Transcript}");
        // EndpointShut (#57, kernel-tests EndpointShutTests).
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: endpoint-shut: queued and later calls ended with the reason the server gave"),
            $"{arch}: EndpointShut's reasons were wrong.\n{result.Transcript}");
        // ProcessThread and ProcessRead (#61), and ProcessSetName's refusals (#125): kernel-tests DebugCallTests.
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: debug-calls: threads, memory and names were given and refused as they should be"),
            $"{arch}: a debugger's call was wrong.\n{result.Transcript}");
        // ProcessWrite (#193): kernel-tests DebugWriteTests.
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: debug-write: three running threads stopped at a breakpoint and went on without it"),
            $"{arch}: a breakpoint was not written as it should be.\n{result.Transcript}");
        // ThreadStep and DebuggedProcess.PrepareStep (#194): kernel-tests StepTests.
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: debug-step: every step ended where it should, and nothing was left of them"),
            $"{arch}: a step was wrong.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    private static async Task<(IReadOnlyList<string> Lines, ProcessResult Result)> BootAsync(string arch, string scenario)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: FourCpus, scenario: scenario);
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} {scenario} did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        return (SerialOutput.Lines(result.StandardOutput), result);
    }
}
