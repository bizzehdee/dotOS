using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// A failed bounds check reaches RhpFallbackFailFast, which panics without a trap: the backtrace starts in
/// the panic itself and names the bounds check and its callers.
/// </summary>
public sealed class PanicTests
{
    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task FailFastPanicsWithASymbolizedBacktrace(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, scenario: "fail-fast");

        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        var lines = SerialOutput.Lines(result.StandardOutput);

        Assert.False(result.TimedOut, $"{arch} fail-fast did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        string[] expected =
        [
            "panic: index out of range",
            "backtrace:",
            // ILC inlines the throw helper into the bounds check, so the frames are the panic, dk_fail, the check, then its callers.
            Backtrace.Frame("DotKernel_Kernel_DotKernel_Core_Debug_Panic__Now"),
            Backtrace.Frame("DotKernel_Kernel_DotKernel_Core_Rt_FailFast__Because"),
            Backtrace.Frame("String__get_Item"),
            Backtrace.Frame("DotKernel_Kernel_DotKernel_Core_Boot_TestScenario__RunIfRequested"),
            Backtrace.Frame("DotKernel_Kernel_DotKernel_Core_KernelMain__Continue"),
            Backtrace.Frame("_start"),
            "boot stopped: index out of range",
        ];
        foreach (var pattern in expected)
            Assert.True(SerialOutput.HasLine(lines, pattern), $"{arch}: no line matches '{pattern}'.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "registers:"), $"{arch}: a fail-fast has no trap registers.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.FailureExitCode,
            $"{arch}: expected QEMU exit status {Qemu.FailureExitCode}.\n{result.Transcript}");
    }
}
