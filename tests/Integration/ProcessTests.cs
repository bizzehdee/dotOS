using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// Process and thread creation from user mode (#115): a second thread in the caller's own process, and a child built from
/// an empty process that runs code mapped into it and reports its exit through its supervisor notification, as does one a
/// fault kills (#40). Quotas (#38):
/// runaway allocation refused at the limit, a child's quota carved and returned, and the next process unaffected.
/// </summary>
public sealed class ProcessTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AProcessStartsASecondThreadOfItsOwn(string arch) =>
        await CapabilityTests.RunAsync(arch, "user-thread-create", "threads: a second thread ran and signalled");

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AChildBuiltFromNothingRunsAndReportsItsExit(string arch) =>
        await CapabilityTests.RunAsync(arch, "user-spawn", "spawn: the child ran from an empty process and exited with 42");

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AChildKilledByAFaultIsReportedToItsSupervisor(string arch) =>
        await CapabilityTests.RunAsync(arch, "user-spawn", "spawn: a child killed by a fault was reported to its supervisor");

    /// <summary>QEMU's caches are coherent, so what a real CPU needs (#116) shows only in the kernel's own count and its code.</summary>
    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task EveryExecutableMappingIsSynchronisedWithInstructionFetch(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: ["-smp", "4"], scenario: "user-spawn");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} user-spawn did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(SerialOutput.Lines(result.StandardOutput), "user-spawn: instruction fetch was synchronised for each executable mapping"),
            $"{arch}: the kernel did not report it.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    /// <summary>
    /// The kernel, not kernel-tests, prints the scenario's last line, so it has no "user kernel-tests: " prefix and cannot
    /// go through <see cref="CapabilityTests.RunAsync"/>.
    /// </summary>
    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task RunawayAllocationIsRefusedAndTheSystemCarriesOn(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: ["-smp", "4"], scenario: "user-quota");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} user-quota did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: quota: runaway memory, threads and endpoints refused; a child's quota carved and returned"),
            $"{arch}: the quota test did not report success.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: caps: initial handles named their objects with every right; bad handles refused"),
            $"{arch}: the process after the quota test did not report success.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user-quota: free frames equal after both rounds, and the next process ran"),
            $"{arch}: user-quota did not report success.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{arch}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
