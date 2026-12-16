using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The kernel's CPU detection on CPU models other than run.sh's defaults: both x86 vendors (plan §17.1),
/// an arm64 core with PAN, riscv64 extensions that QEMU's rv64 lacks by default (the kernel reads them
/// from the device tree), and an x64 CPU below the x86-64-v2 baseline, which the kernel must refuse.
/// </summary>
public sealed class CpuModelTests
{
    [Theory]
    [InlineData("x64", "EPYC-v4", "CPU: AMD, CPUID signature 0x[0-9a-f]{8}", Qemu.SuccessExitCode)]
    [InlineData("x64", "Skylake-Client-v4", "CPU: Intel, CPUID signature 0x[0-9a-f]{8}", Qemu.SuccessExitCode)]
    [InlineData("arm64", "cortex-a76", "  PAN: enabled", Qemu.SuccessExitCode)]
    [InlineData("riscv64", "rv64,v=true", "  V: present", Qemu.SuccessExitCode)]
    [InlineData("riscv64", "rv64,zicond=true", "  Zicond: present", Qemu.SuccessExitCode)]
    [InlineData("x64", "qemu64", "boot stopped: CPU lacks x86-64-v2", Qemu.FailureExitCode)]
    public async Task TheKernelReportsTheCpuModel(string arch, string cpuModel, string expectedLine, int expectedExitCode)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: ["-cpu", cpuModel]);

        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        var lines = SerialOutput.Lines(result.StandardOutput);

        Assert.False(result.TimedOut, $"{arch} on {cpuModel} did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, expectedLine), $"{arch} on {cpuModel}: no line matches '{expectedLine}'.\n{result.Transcript}");
        Assert.True(result.ExitCode == expectedExitCode,
            $"{arch} on {cpuModel}: expected QEMU exit status {expectedExitCode}.\n{result.Transcript}");
    }
}
