using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// Exceptions in user programs (#120) on every architecture with 4 CPUs: each case in the order that .NET has, also on many threads while garbage is collected; running out of memory;
/// and what nobody catches, which ends the process with 255 and its message, before any <c>finally</c>.
/// </summary>
public sealed class ExceptionTests
{
    public static TheoryData<string, string> Machines => new()
    {
        { "x64", "" },
        { "arm64", "" },
        { "arm64", "neoverse-v1" },         // signs return addresses
        { "riscv64", "" },
    };

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task EverythingHappensInTheOrderThatDotNetHas(string arch, string cpu)
    {
        _ = RepositoryLayout.KernelImage(arch);
        string[] arguments = cpu.Length == 0 ? CapabilityTests.FourCpus : [.. CapabilityTests.FourCpus, "-cpu", cpu];
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: arguments, scenario: "user-exceptions");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} user-exceptions did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);

        string[] expected =
        [
            "everything happens in the order that .NET has", "and also on many threads while garbage is collected", "running out of memory was caught three times",
        ];
        foreach (var line in expected)
            Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: exceptions: " + line), $"{arch}: not \"{line}\".\n{result.Transcript}");
        Assert.Equal(2, lines.Count(line => line.Contains("user kernel-tests: exceptions: nobody catches this", StringComparison.Ordinal)));
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: unhandled exception"), $"{arch}: one without a message said nothing.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: out of memory"), $"{arch}: the reason is missing.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, ".*a finally ran although nobody catches it"), $"{arch}: a finally ran.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user-exceptions: each that nobody caught ended its process with 255"), $"{arch}: user-exceptions failed.\n{result.Transcript}");
        foreach (var line in lines.Where(line => line.Contains(" ns to throw and catch ", StringComparison.Ordinal)))
            TestContext.Current.TestOutputHelper?.WriteLine($"{arch}: {line}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
