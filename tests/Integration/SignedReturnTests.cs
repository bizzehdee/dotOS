using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// Signed return addresses (#105, arm64 with PAC): the kernel and each program have a key of their own, and neither returns to an
/// address that somebody wrote over the one it saved.
/// </summary>
public sealed class SignedReturnTests
{
    /// <summary>Two ways to fail: a poisoned address, which nothing is mapped at, and an exception from the check itself (FEAT_FPAC).</summary>
    [Theory]
    [InlineData("neoverse-v1", "instruction abort, same EL", "execute of 0x[0-9a-f]{16}, not mapped")]
    [InlineData("cortex-a710", "pointer authentication failure", null)]
    public async Task AForgedReturnAddressIsNotUsed(string cpu, string cause, string? access)
    {
        var (lines, result) = await BootAsync("arm64", "signed-returns", ["-cpu", cpu, "-smp", "2"]);

        Assert.True(SerialOutput.HasLine(lines, "signed-returns: three keys, and the program that forged a return address was ended; now the kernel"),
            $"{cpu}: a program's return addresses are not protected.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "panic: unhandled trap"), $"{cpu}: the kernel did not panic.\n{result.Transcript}");
        var panic = lines.SkipWhile(line => !line.StartsWith("panic: ", StringComparison.Ordinal)).ToList();
        Assert.True(SerialOutput.HasLine(panic, $"  cause: {cause} \\(ESR 0x[0-9a-f]+\\)"), $"{cpu}: another cause.\n{result.Transcript}");
        Assert.True(access is null || SerialOutput.HasLine(panic, $"  access: {access}"), $"{cpu}: another access.\n{result.Transcript}");
        // The signatures are off again in what the panic lists.
        Assert.True(SerialOutput.HasLine(panic, "  #[0-9]+ 0xffffffff[0-9a-f]{8} \\S*UserScenarios__SignedReturns\\+0x[0-9a-f]+"),
            $"{cpu}: the backtrace does not name the caller.\n{result.Transcript}");
        Assert.True(result.ExitCode != Qemu.SuccessExitCode, $"{cpu}: the kernel carried on.\n{result.Transcript}");
    }

    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task OtherCpusRunTheSameKernelWithoutSigning(string arch)
    {
        var (lines, result) = await BootAsync(arch, "signed-returns", []);

        Assert.True(SerialOutput.HasLine(lines, "signed-returns: not on this CPU"), $"{arch}: it signs.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    /// <summary>Threads move between CPUs that all have the key, also after one was off, with the kernel at EL1 and at EL2.</summary>
    [Theory]
    [InlineData("off", "cpu-hot-plug", "cpu-hot-plug: 100 times off and on, threads seen on a stopped CPU: 0, late sleepers: 0")]
    [InlineData("on", "cpu-hot-plug", "cpu-hot-plug: 100 times off and on, threads seen on a stopped CPU: 0, late sleepers: 0")]
    [InlineData("off", "user-threads", "user-threads: 2 address spaces, 8 threads, .*spaces isolated")]
    [InlineData("off", "ipc-pingpong", "ipc-pingpong: .*")]
    [InlineData("off", "user-gc", "user-gc: .*")]
    public async Task TheSystemWorksWithSignedReturns(string hypervisorLevel, string scenario, string expected)
    {
        var (lines, result) = await BootAsync("arm64", scenario, ["-cpu", "neoverse-v1", "-smp", "4", "-machine", $"virtualization={hypervisorLevel}"]);

        Assert.True(SerialOutput.HasLine(lines, "  PAuth: enabled"), $"{scenario}: return addresses are not signed.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, expected), $"{scenario}: no result.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{scenario}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    private static async Task<(IReadOnlyList<string> Lines, ProcessResult Result)> BootAsync(string arch, string scenario, string[] arguments)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: arguments, scenario: scenario);
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        return (SerialOutput.Lines(result.StandardOutput), result);
    }
}
