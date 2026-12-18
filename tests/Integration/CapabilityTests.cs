using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// Capabilities (#33 on), checked from user mode by tests/UserPrograms/KernelTests: each scenario runs one of its tests,
/// which prints what it checked and exits with 0 only when everything held.
/// </summary>
public sealed class CapabilityTests
{
    internal static readonly string[] FourCpus = ["-smp", "4"];

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task InitialHandlesNameTheirObjectsAndBadHandlesAreRefused(string arch) =>
        await RunAsync(arch, "user-caps", "caps: initial handles named their objects with every right; bad handles refused");

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task RevokeCascadesAndCloseReparents(string arch) =>
        await RunAsync(arch, "user-revoke", "revoke: rights only shrank, revoke cascaded, close re-parented");

    internal static async Task RunAsync(string arch, string scenario, string expected)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: FourCpus, scenario: scenario);
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} {scenario} did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: " + System.Text.RegularExpressions.Regex.Escape(expected)),
            $"{arch}: {scenario} did not report success.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{arch}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
