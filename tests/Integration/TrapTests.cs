using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// Each test scenario (src/Kernel/Core/Boot/TestScenario.cs) makes the kernel fault on purpose. The trap
/// must reach the kernel's dispatcher, be decoded into portable terms, and panic with a backtrace named
/// from the kernel's symbols down to its entry, then end QEMU with the failure status.
/// </summary>
public sealed class TrapTests
{
    private const string Hex64 = "0x[0-9a-f]{16}";

    public static TheoryData<string, string, string, string?> Scenarios
    {
        get
        {
            var data = new TheoryData<string, string, string, string?>();
            foreach (var arch in new[] { "x64", "arm64", "riscv64" })
            {
                data.Add(arch, "page-fault", "memory fault", "read of 0x0000000000000008, not mapped");
                data.Add(arch, "write-code", "memory fault", $"write of {Hex64}, permission denied");
                data.Add(arch, "execute-data", "memory fault", $"execute of {Hex64}, permission denied");
                data.Add(arch, "invalid-instruction", "invalid instruction", null);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task TheScenarioTrapsAndPanicsWithASymbolizedBacktrace(string arch, string scenario, string kind, string? access)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, scenario: scenario);

        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        var lines = SerialOutput.Lines(result.StandardOutput);

        Assert.False(result.TimedOut, $"{arch} {scenario} did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        var programCounter = arch == "x64" ? "rip" : "pc";
        List<string> expected =
        [
            "panic: unhandled trap",
            $"trap: {kind}",
            "  cause: .+ \\((vector|ESR|scause) 0x[0-9a-f]+\\)",
            $"  pc: {Hex64}",
            "registers:",
            $".*  {programCounter} {Hex64}.*",
            "backtrace:",
            Backtrace.Frame("DotKernel_Kernel_DotKernel_Core_Boot_TestScenario__RunIfRequested"),
            Backtrace.Frame("DotKernel_Kernel_DotKernel_Core_KernelMain__Run"),
            Backtrace.Frame("_start"),
            "boot stopped: unhandled trap",
        ];
        if (access is not null)
            expected.Add($"  access: {access}");
        foreach (var pattern in expected)
            Assert.True(SerialOutput.HasLine(lines, pattern), $"{arch} {scenario}: no line matches '{pattern}'.\n{result.Transcript}");
        if (access is null)
            Assert.False(SerialOutput.HasLine(lines, "  access: .*"), $"{arch} {scenario}: unexpected access line.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.FailureExitCode,
            $"{arch} {scenario}: expected QEMU exit status {Qemu.FailureExitCode}.\n{result.Transcript}");
    }
}
