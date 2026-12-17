using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// A trap that returns (src/Kernel/Core/Boot/TrapScenarios.cs, M4 #22): the fp-trap scenario takes a
/// breakpoint whose C# handler clobbers every register a callee may change, and checks that the code it
/// interrupted gets back its general registers, FP/SIMD registers and FP control register unchanged.
/// x64 runs twice: once with XSAVE, and once on a CPU without it, where the trap entry uses FXSAVE.
/// </summary>
public sealed class TrapReturnTests
{
    [Theory]
    [InlineData("x64", null)]
    [InlineData("x64", "max,-xsave")]
    [InlineData("arm64", null)]
    [InlineData("riscv64", null)]
    public async Task ATrapReturnsEveryRegisterUnchanged(string arch, string? cpuModel)
    {
        _ = RepositoryLayout.KernelImage(arch);
        string[]? cpu = cpuModel is null ? null : ["-cpu", cpuModel];
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: cpu, scenario: "fp-trap");

        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        var lines = SerialOutput.Lines(result.StandardOutput);

        var machine = cpuModel is null ? arch : $"{arch} on {cpuModel}";
        Assert.False(result.TimedOut, $"{machine} did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "trap check failed: .*"), $"{machine}: a register changed.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "fp-trap: [0-9]+ general registers, [0-9]+ bytes of FP/SIMD registers and the FP control register preserved across a trap"),
            $"{machine}: no fp-trap result.\n{result.Transcript}");
        if (cpuModel is not null)
            Assert.True(SerialOutput.HasLine(lines, "  XSAVE: absent"), $"{machine}: the CPU still reports XSAVE.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{machine}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
