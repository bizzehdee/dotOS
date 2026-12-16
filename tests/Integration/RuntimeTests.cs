using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The runtime helpers' scenarios (src/Kernel/Core/Boot/RuntimeScenarios.cs): every language feature the
/// helpers support, checked; then a failed cast, a mismatched covariant array store, a `throw`, a write
/// past a stack buffer and a write to the stack cookie, each of which must stop the kernel.
/// </summary>
public sealed class RuntimeTests
{
    private const string Scenarios = "DotKernel_Kernel_DotKernel_Core_Boot_RuntimeScenarios__";

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task EveryLanguageFeatureTheHelpersSupportWorks(string arch)
    {
        var (lines, result) = await BootAsync(arch, "runtime");

        Assert.False(SerialOutput.HasLine(lines, "runtime check failed: .*"), $"{arch}: a check failed.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "runtime: [1-9][0-9]+ checks passed"), $"{arch}: no runtime result.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AFailedCastPanicsNamingBothTypes(string arch)
    {
        var (lines, result) = await BootAsync(arch, "bad-cast");

        Assert.True(SerialOutput.HasLine(lines, "panic: invalid cast"), $"{arch}: no invalid-cast panic.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "  from: _ZTV[0-9]+DotKernel_Kernel_DotKernel_Core_Boot_Square 0x[0-9a-f]{16}"),
            $"{arch}: the panic does not name the source type.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "  to: _ZTV[0-9]+DotKernel_Kernel_DotKernel_Core_Boot_Rectangle 0x[0-9a-f]{16}"),
            $"{arch}: the panic does not name the target type.\n{result.Transcript}");
        AssertStoppedIn(arch, lines, result, "BadCast");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task StoringASiblingTypeIntoACovariantArrayPanics(string arch)
    {
        var (lines, result) = await BootAsync(arch, "array-store");

        Assert.True(SerialOutput.HasLine(lines, "panic: array element type mismatch"), $"{arch}: no array-store panic.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "  array of: _ZTV[0-9]+DotKernel_Kernel_DotKernel_Core_Boot_Square 0x[0-9a-f]{16}"),
            $"{arch}: the panic does not name the element type.\n{result.Transcript}");
        AssertStoppedIn(arch, lines, result, "ArrayStore");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AThrowPanicsNamingTheExceptionType(string arch)
    {
        var (lines, result) = await BootAsync(arch, "throw");

        Assert.True(SerialOutput.HasLine(lines, "panic: unhandled exception"), $"{arch}: no exception panic.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "  type: _ZTV[0-9]+DotKernel_Kernel_DotKernel_Core_Boot_ScenarioException 0x[0-9a-f]{16}"),
            $"{arch}: the panic does not name the exception type.\n{result.Transcript}");
        AssertStoppedIn(arch, lines, result, "Throw");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AWritePastAStackBufferIsCaughtByTheStackCookie(string arch)
    {
        var (lines, result) = await BootAsync(arch, "stack-overrun");

        Assert.True(SerialOutput.HasLine(lines, "panic: fail-fast"), $"{arch}: the overrun was not caught.\n{result.Transcript}");
        AssertStoppedIn(arch, lines, result, "StackOverrun");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheStackCookieIsReadOnlyAfterBoot(string arch)
    {
        var (lines, result) = await BootAsync(arch, "write-cookie");

        Assert.True(SerialOutput.HasLine(lines, "panic: unhandled trap"), $"{arch}: no panic.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "  access: write of 0x[0-9a-f]{16}, permission denied"),
            $"{arch}: the write was not refused for lack of permission.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.FailureExitCode, $"{arch}: expected exit {Qemu.FailureExitCode}.\n{result.Transcript}");
    }

    private static void AssertStoppedIn(string arch, IReadOnlyList<string> lines, ProcessResult result, string scenario)
    {
        Assert.True(SerialOutput.HasLine(lines, Backtrace.Frame(Scenarios + scenario)),
            $"{arch}: the backtrace does not name the scenario.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.FailureExitCode, $"{arch}: expected exit {Qemu.FailureExitCode}.\n{result.Transcript}");
    }

    private static async Task<(IReadOnlyList<string> Lines, ProcessResult Result)> BootAsync(string arch, string scenario)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, scenario: scenario);
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} {scenario} did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        return (SerialOutput.Lines(result.StandardOutput), result);
    }
}
