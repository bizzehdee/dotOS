using System.Text.RegularExpressions;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// Page ownership (plan P4, src/Kernel/Core/Boot/OwnershipScenarios.cs): owners follow frames, freed
/// frames come back zeroed, Map refuses write+execute, freeing a frame of the kernel image, which is
/// not RAM the allocator manages, panics, and the kernel image cannot be written through the direct map.
/// </summary>
public sealed partial class OwnershipTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task OwnersAreTrackedFreedFramesAreZeroedAndWriteExecuteIsRefused(string arch)
    {
        var (lines, result) = await BootAsync(arch, "ownership");

        Assert.True(SerialOutput.HasLine(lines, "ownership: owners tracked, frames zeroed on free, write\\+execute refused"),
            $"{arch}: no ownership result.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task FreeingAFrameThatIsNotManagedRamPanics(string arch)
    {
        var (lines, result) = await BootAsync(arch, "free-reserved");

        Assert.True(SerialOutput.HasLine(lines, "panic: freed a frame that is not RAM the allocator manages"),
            $"{arch}: no panic for the reserved frame.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.FailureExitCode, $"{arch}: expected exit {Qemu.FailureExitCode}.\n{result.Transcript}");
    }

    // The kernel's code is readable but not writable through the direct map (#112): a writable alias
    // would let code be changed and then run through the image mapping.
    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheKernelImageIsReadOnlyThroughTheDirectMap(string arch)
    {
        var (lines, result) = await BootAsync(arch, "write-code-alias");

        var alias = lines.Select(line => AliasLine().Match(line)).FirstOrDefault(match => match.Success);
        Assert.True(alias is not null, $"{arch}: the scenario did not read its code through the alias.\n{result.Transcript}");
        var address = alias!.Groups["address"].Value;
        Assert.True(SerialOutput.HasLine(lines, "panic: unhandled trap"), $"{arch}: no panic.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, $"  access: write of {address}, permission denied"),
            $"{arch}: the write to the alias {address} was not refused for lack of permission.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.FailureExitCode, $"{arch}: expected exit {Qemu.FailureExitCode}.\n{result.Transcript}");
    }

    [GeneratedRegex("^code alias: (?<address>0x[0-9a-f]{16}) reads 0x[0-9a-f]{2}$")]
    private static partial Regex AliasLine();

    private static async Task<(IReadOnlyList<string> Lines, ProcessResult Result)> BootAsync(string arch, string scenario)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, scenario: scenario);
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} {scenario} did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        return (SerialOutput.Lines(result.StandardOutput), result);
    }
}
