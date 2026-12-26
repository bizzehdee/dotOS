using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The BCL subset (#44) on every architecture with 4 CPUs: collections, strings, formatting, parsing and delegates, twice
/// with no frames leaked; a string's hash differing between two processes (randomized per process); and an unhandled
/// failure or a ProcessExit on a second thread ending the whole process with its code.
/// </summary>
public sealed class BclTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheBclSubsetWorksAndFailuresEndTheProcess(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: CapabilityTests.FourCpus, scenario: "user-bcl");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} user-bcl did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);

        Assert.Equal(2, lines.Count(line => line.Contains("user kernel-tests: bcl: lists, dictionaries, strings, formatting, parsing and delegates work", StringComparison.Ordinal)));
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: crypto: every published vector is right"), $"{arch}: the crypto library fails.\n{result.Transcript}");
        var hashes = lines.Where(line => line.Contains("user kernel-tests: bcl-hash: ", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, hashes.Count);
        Assert.NotEqual(hashes[0], hashes[1]);
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: Dictionary: key not found"), $"{arch}: the failure's reason was not printed.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user-bcl: no frames leaked, and a failure or ProcessExit ended the whole process with its code"),
            $"{arch}: user-bcl failed.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{arch}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
