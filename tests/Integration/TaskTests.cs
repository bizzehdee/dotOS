using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// Tasks in user programs (#231) on every architecture with 4 CPUs: each case ends as on .NET, also with many small tasks while garbage is collected; a process with no thread to spare
/// does all of its work; one that leaves work behind ends with the code of its <c>Main</c>; and what an <c>async void</c> method throws ends the process.
/// </summary>
public sealed class TaskTests
{
    [Theory]
    [MemberData(nameof(ExceptionTests.Machines), MemberType = typeof(ExceptionTests))]
    public async Task TasksDoWhatTheyDoOnDotNet(string arch, string cpu)
    {
        var (lines, transcript) = await Run(arch, cpu, "user-tasks");

        string[] twice = ["tasks: everything ends as on .NET", "tasks: each of many ran once, and was awaited", "tasks-few: all work was done"];
        foreach (var expected in twice)
            Assert.True(lines.Count(line => line.Contains("user kernel-tests: " + expected, StringComparison.Ordinal)) == 2, $"{arch}: not \"{expected}\" twice.\n{transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: tasks: the last thread of the program ends"), $"{arch}: the process did not wait for its own thread.\n{transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: tasks: from async void"), $"{arch}: the exception was not said.\n{transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user-tasks: no frames leaked, and processes end as they should"), $"{arch}: user-tasks failed.\n{transcript}");
    }

    [Theory]
    [MemberData(nameof(ExceptionTests.Machines), MemberType = typeof(ExceptionTests))]
    public async Task TheirSpeedIsMeasured(string arch, string cpu)
    {
        var (lines, transcript) = await Run(arch, cpu, "user-tasks-speed");

        var measured = lines.Where(line => line.Contains("tasks-speed: ", StringComparison.Ordinal)).ToArray();
        Assert.True(measured.Length == 2, $"{arch}: not two measurements.\n{transcript}");
        foreach (var line in measured)
            TestContext.Current.TestOutputHelper?.WriteLine($"{arch} {cpu}: {line}");
    }

    private static async Task<(IReadOnlyList<string> Lines, string Transcript)> Run(string arch, string cpu, string scenario)
    {
        _ = RepositoryLayout.KernelImage(arch);
        string[] arguments = cpu.Length == 0 ? CapabilityTests.FourCpus : [.. CapabilityTests.FourCpus, "-cpu", cpu];
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: arguments, scenario: scenario);
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} {scenario} did not finish.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
        return ([.. SerialOutput.Lines(result.StandardOutput)], result.Transcript);
    }
}
