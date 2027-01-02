using System.Text.RegularExpressions;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary><c>dk symbolize</c> (#206) on the reports of programs that crash on purpose at a line that is known: an app and a program of the system, and a driver.</summary>
public sealed partial class CrashReportTests
{
    private static readonly TimeSpan ToolTimeout = TimeSpan.FromMinutes(2);
    private static readonly string Programs = Path.Combine(RepositoryLayout.RepositoryRoot, "tests", "UserPrograms");

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ACrashOfAnAppAndASystemProgramIsNamed(string arch)
    {
        var log = await RunAsync(arch, "log-config");
        await AssertNamedAsync(log, "app.crash-app-plain", "CrashApp/Program.cs", "return s_nothing.Value;");
        await AssertNamedAsync(log, "system.subsystem-tests", "SubsystemTests/Program.cs", "return s_nothing.Length;");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ACrashOfADriverIsNamed(string arch)
    {
        var log = await RunAsync(arch, "devices", "-device", "edu,dma_mask=0xffffffffffffffff");
        await AssertNamedAsync(log, "driver.edu-driver", "EduDriver/EduInstance.cs", "return (Status)s_nothing.Length;");
    }

    [Fact]
    public async Task AProgramOfAnotherBuildIsRefused()
    {
        _ = RepositoryLayout.KernelImage("x64");
        var another = Path.Combine(RepositoryLayout.OutDirectory, "x64", "symbols", "hello-app");
        var (code, text, errors) = await SymbolizeAsync("crash of app.x: #PF page fault at +0x10 of build 0123456789abcdef\n", "--program", another);
        Assert.True(code == 1 && text.Contains("no program of build 0123456789abcdef", StringComparison.Ordinal), text + errors);
        Assert.Matches("hello-app' is build [0-9a-f]{16}, and the report is of build 0123456789abcdef", errors);

        (code, _, errors) = await SymbolizeAsync("nothing here\n");
        Assert.True(code == 2 && errors.Contains("there is no place", StringComparison.Ordinal), errors);
        (code, _, errors) = await SymbolizeAsync("", "--program", Path.Combine(Programs, "CrashApp", "Program.cs"));
        Assert.True(code == 2 && errors.Contains("is no program of dotOS", StringComparison.Ordinal), errors);
    }

    private static async Task<string> RunAsync(string arch, string scenario, params string[] devices)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, scenario: scenario, qemuArguments: [.. CapabilityTests.FourCpus, .. devices]);
        var result = await qemu.WaitAsync(Qemu.BootTimeout + TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: {scenario} failed.\n{result.Transcript}");
        return result.StandardOutput;
    }

    private static async Task AssertNamedAsync(string log, string component, string source, string line)
    {
        var report = log.Split('\n').FirstOrDefault(each => each.Contains($"crash of {component}: ", StringComparison.Ordinal));
        Assert.True(report != null, $"no report of {component}.\n{log}");
        // Not where the program was: that the kernel writes for whoever is at the machine.
        foreach (Match at in KernelsPlace().Matches(log))
            Assert.DoesNotContain(at.Groups[1].Value.TrimStart('0'), report, StringComparison.Ordinal);

        source = Path.Combine([Programs, .. source.Split('/')]);
        var number = Array.FindIndex(await File.ReadAllLinesAsync(source, TestContext.Current.CancellationToken), each => each.Contains(line, StringComparison.Ordinal)) + 1;
        var (code, text, errors) = await SymbolizeAsync(report + "\n");
        Assert.True(code == 0 && number > 0 && text.Contains($" in {source}:{number}\n", StringComparison.Ordinal), $"expected {source}:{number}.\n{text}{errors}");
    }

    private static async Task<(int? Code, string Text, string Errors)> SymbolizeAsync(string report, params string[] more)
    {
        var file = Path.Combine(RepositoryLayout.OutDirectory, $"test-report-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(file, report, TestContext.Current.CancellationToken);
        try
        {
            var result = await ExternalProcess.RunAsync("dotnet", [Path.Combine(RepositoryLayout.RepositoryRoot, "tools", "Dk", "bin", "Release", "net11.0", "dk.dll"), "--root", RepositoryLayout.RepositoryRoot, "symbolize", file, .. more],
                RepositoryLayout.RepositoryRoot, ToolTimeout, TestContext.Current.CancellationToken);
            return (result.ExitCode, result.StandardOutput, result.StandardError);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [GeneratedRegex("  pc: 0x([0-9a-f]{16})")]
    private static partial Regex KernelsPlace();
}
