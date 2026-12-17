using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// Process and thread creation from user mode (#115): a second thread in the caller's own process, and a child built from
/// an empty process that runs code mapped into it and reports its exit through its supervisor notification.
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
}
