using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The kernel primitives for API subsystems (#41) on every architecture: a process catching its own null-pointer faults
/// through exception ports and resuming (M7's exit criterion), thread suspension and register state, and futexes.
/// </summary>
public sealed class ApiPrimitiveTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AProcessCatchesItsOwnNullPointerFaultThroughAnExceptionPortAndResumes(string arch) =>
        await CapabilityTests.RunAsync(arch, "user-exception", "exception: two null-pointer faults caught through exception ports, and the thread resumed");

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ASuspendedThreadIsStoppedReadRedirectedAndResumed(string arch) =>
        await CapabilityTests.RunAsync(arch, "user-suspend", "suspend: suspended, read, redirected and resumed; nested; a blocked thread stopped on its way out");

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task FutexesWaitWakeAndTimeOut(string arch) =>
        await CapabilityTests.RunAsync(arch, "user-futex", "futex: woken, refused on a mismatch, timed out, and bad words refused");
}
