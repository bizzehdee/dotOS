using System.Text.RegularExpressions;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The user/kernel boundary's hardening (#32): ASLR places each process at a random base; random and malformed syscalls
/// from a fuzzer leave the kernel running; and the boot log says which speculative-execution measures are in place and
/// what the CPU reports about the rest.
/// </summary>
public sealed partial class HardeningTests
{
    private static readonly string[] FourCpus = ["-smp", "4"];

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task EachBootLoadsInitAtAnotherBaseAndStack(string arch)
    {
        var first = await BootAsync(arch, "init");
        var second = await BootAsync(arch, "init");
        var a = Placement(first.Lines, arch);
        var b = Placement(second.Lines, arch);

        Assert.NotEqual(a.Base, b.Base);
        Assert.NotEqual(a.StackTop, b.StackTop);
        Assert.True(SerialOutput.HasLine(first.Lines, "aslr: [0-9]+-bit user half, image base [0-9]+ bits, stack top [0-9]+ bits of entropy"),
            $"{arch}: no ASLR report.\n{first.Result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheKernelSurvivesTheSyscallFuzzer(string arch)
    {
        var (lines, result) = await BootAsync(arch, "syscall-fuzz");

        Assert.Equal(3, lines.Count(l => FuzzLine().IsMatch(l)));
        Assert.True(SerialOutput.HasLine(lines, "syscall-fuzz: 3 seeds, 60000 calls, kernel still running"),
            $"{arch}: the fuzz run did not finish.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{arch}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    /// <summary>The opt-in long run (DK_FUZZ_LONG=1, decided 2026-12-17): a random seed, printed, and 500,000 calls.</summary>
    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheKernelSurvivesALongFuzzRunWithARandomSeed(string arch)
    {
        if (Environment.GetEnvironmentVariable("DK_FUZZ_LONG") != "1")
            Assert.Skip("the long fuzz run is opt-in: set DK_FUZZ_LONG=1");

        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: FourCpus, scenario: "syscall-fuzz-random");
        var result = await qemu.WaitAsync(TimeSpan.FromMinutes(20), TestContext.Current.CancellationToken);
        var lines = SerialOutput.Lines(result.StandardOutput);
        var seed = lines.FirstOrDefault(l => l.StartsWith("syscall-fuzz-random: seed ", StringComparison.Ordinal)) ?? "no seed line";
        TestContext.Current.SendDiagnosticMessage($"{arch}: {seed}");

        Assert.False(result.TimedOut, $"{arch} ({seed}) did not finish.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "syscall-fuzz-random: kernel still running"), $"{arch} ({seed}) failed.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch} ({seed}): expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    [Theory]
    [InlineData("x64", "speculation: Meltdown: not affected \\(AMD\\)")]
    [InlineData("arm64", "warning: speculation: Meltdown: not reported by the CPU \\(CSV3 clear\\); page-table isolation not yet applied \\(#113\\)")]
    [InlineData("riscv64", "warning: speculation: Meltdown: not reported by the CPU \\(no architectural reporting\\); page-table isolation not yet applied \\(#113\\)")]
    public async Task TheBootLogReportsSpeculativeExecutionMeasures(string arch, string meltdown)
    {
        var (lines, result) = await BootAsync(arch, "init");

        Assert.True(SerialOutput.HasLine(lines, "speculation: syscall number clamped \\(Spectre v1\\), kernel values cleared from registers on return"),
            $"{arch}: the syscall boundary's measures are not reported.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, meltdown), $"{arch}: unexpected Meltdown report.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "(warning: )?speculation: Spectre v2: .*"), $"{arch}: no Spectre v2 report.\n{result.Transcript}");
    }

    private static (ulong Base, ulong StackTop) Placement(IReadOnlyList<string> lines, string arch)
    {
        var match = lines.Select(l => PlacementLine().Match(l)).FirstOrDefault(m => m.Success);
        Assert.True(match is not null, $"{arch}: no placement line for init.");
        return (Convert.ToUInt64(match!.Groups["base"].Value, 16), Convert.ToUInt64(match.Groups["stack"].Value, 16));
    }

    private static async Task<(IReadOnlyList<string> Lines, ProcessResult Result)> BootAsync(string arch, string scenario)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: FourCpus, scenario: scenario);
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} {scenario} did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        return (SerialOutput.Lines(result.StandardOutput), result);
    }

    [GeneratedRegex(@"^init: process [0-9]+, loaded at 0x(?<base>[0-9a-f]{16}), entry 0x[0-9a-f]{16}, stack top 0x(?<stack>[0-9a-f]{16}), [0-9]+ pages$")]
    private static partial Regex PlacementLine();

    [GeneratedRegex(@"^user syscall-fuzzer: fuzz: seed [123], 20000 calls, .*, other 0$")]
    private static partial Regex FuzzLine();
}
