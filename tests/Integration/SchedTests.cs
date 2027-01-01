using System.Globalization;
using System.Text.RegularExpressions;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// M5's exit (plan §6, M5; src/Kernel/Core/Boot/SchedScenarios.cs, #26), on every architecture with
/// -smp 4 and -smp 8,sockets=1,cores=4,threads=2: CPU-bound threads keep every CPU busy; two groups of equal
/// weight, one with four times the threads, get equal CPU within 5 percentage points; a thread with a 0.5 ms
/// slice wakes within 5 ms of its due time at the 99th percentile while every CPU is loaded. And with -smp 4:
/// a real-time thread keeps to its budget, a pinned thread stays where it is pinned, and idle CPUs take no
/// timer interrupt. Each scenario checks itself; the tests also read its numbers.
/// </summary>
public sealed partial class SchedTests
{
    public static TheoryData<string, string> Machines => new()
    {
        { "x64", "4" }, { "x64", "8,sockets=1,cores=4,threads=2" },
        { "arm64", "4" }, { "arm64", "8,sockets=1,cores=4,threads=2" },
        { "riscv64", "4" }, { "riscv64", "8,sockets=1,cores=4,threads=2" },
    };

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task CpuBoundThreadsKeepEveryCpuBusy(string arch, string smp)
    {
        var (lines, result, machine) = await BootAsync(arch, "sched-busy", smp);
        var match = Find(lines, Busy());

        Assert.True(match is not null, $"{machine}: no result.\n{result.Transcript}");
        Assert.True(Number(match!, "idle") < 5, $"{machine}: a CPU was idle {match!.Groups["idle"].Value}%.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task EqualGroupsGetEqualCpuWhateverTheirThreadCounts(string arch, string smp)
    {
        var (lines, result, machine) = await BootAsync(arch, "sched-groups", smp);
        var match = Find(lines, Groups());

        Assert.True(match is not null, $"{machine}: no result.\n{result.Transcript}");
        Assert.True(Math.Abs(Number(match!, "a") - Number(match!, "b")) <= 5,
            $"{machine}: A {match!.Groups["a"].Value}% and B {match.Groups["b"].Value}%.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task OneThreadTooManyTakesTurnsWithTheOthers(string arch, string smp)
    {
        var (lines, result, machine) = await BootAsync(arch, "sched-turns", smp);
        var match = Find(lines, Turns());

        Assert.True(match is not null, $"{machine}: no result.\n{result.Transcript}");
        Assert.True(Number(match!, "least") >= 85, $"{machine}: a thread got {match!.Groups["least"].Value}% of what another got.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ThreadsThatSleepOftenGetTheirShare(string arch)
    {
        var (lines, result, machine) = await BootAsync(arch, "sched-sleepers", "4");
        var match = Find(lines, Sleepers());

        Assert.True(match is not null, $"{machine}: no result.\n{result.Transcript}");
        Assert.InRange(Number(match!, "share"), 40, 60);
    }

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task AShortSliceThreadWakesOnTimeUnderFullLoad(string arch, string smp)
    {
        var (lines, result, machine) = await BootAsync(arch, "sched-latency", smp);
        var match = Find(lines, Latency());

        Assert.True(match is not null, $"{machine}: no result.\n{result.Transcript}");
        Assert.True(Number(match!, "p99") <= 5, $"{machine}: 99th percentile {match!.Groups["p99"].Value} ms.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ARealTimeThreadKeepsToItsBudget(string arch)
    {
        var (lines, result, machine) = await BootAsync(arch, "sched-rt", "4");
        var match = Find(lines, RealTime());

        Assert.True(match is not null, $"{machine}: no result.\n{result.Transcript}");
        Assert.True(Number(match!, "rt") <= 21, $"{machine}: the real-time thread used {match!.Groups["rt"].Value}%.\n{result.Transcript}");
        Assert.True(Number(match!, "fair") >= 60, $"{machine}: the fair thread got {match!.Groups["fair"].Value}%.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task APinnedThreadStaysOnItsCpu(string arch)
    {
        var (lines, result, machine) = await BootAsync(arch, "sched-affinity", "4");

        Assert.True(SerialOutput.HasLine(lines, "sched-affinity: a thread pinned to CPU 3 ran on CPUs 0x8"), $"{machine}: the pinned thread moved.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task IdleCpusTakeNoTimerInterrupts(string arch)
    {
        var (lines, result, machine) = await BootAsync(arch, "sched-tickless", "4");

        Assert.True(SerialOutput.HasLine(lines, "sched-tickless: the other CPUs took 0 timer interrupts in 1000 ms with nothing to run"),
            $"{machine}: an idle CPU took timer interrupts.\n{result.Transcript}");
    }

    private static async Task<(IReadOnlyList<string> Lines, ProcessResult Result, string Machine)> BootAsync(string arch, string scenario, string smp)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: ["-smp", smp], scenario: scenario);
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        var machine = $"{arch} {scenario} with -smp {smp}";
        Assert.False(result.TimedOut, $"{machine} did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{machine}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
        return (SerialOutput.Lines(result.StandardOutput), result, machine);
    }

    private static Match? Find(IReadOnlyList<string> lines, Regex pattern) =>
        lines.Select(line => pattern.Match(line)).FirstOrDefault(match => match.Success);

    private static double Number(Match match, string group) => double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^sched-busy: [0-9]+ CPUs, 2 threads each, the most idle (?<idle>[0-9.]+)% of 2000 ms$")]
    private static partial Regex Busy();

    [GeneratedRegex(@"^sched-groups: A \([0-9]+ threads\) (?<a>[0-9.]+)%, B \([0-9]+ threads\) (?<b>[0-9.]+)% of their CPU time$")]
    private static partial Regex Groups();

    [GeneratedRegex(@"^sched-turns: of [0-9]+ threads the last got (?<least>[0-9.]+)% of what the first got$")]
    private static partial Regex Turns();

    [GeneratedRegex(@"^sched-sleepers: threads that sleep often got (?<share>[0-9.]+)% of their and the others' CPU time$")]
    private static partial Regex Sleepers();

    [GeneratedRegex(@"^sched-latency: 500 wake-ups under full load, 99th percentile (?<p99>[0-9.]+) ms, worst [0-9.]+ ms$")]
    private static partial Regex Latency();

    [GeneratedRegex(@"^sched-rt: real-time thread (?<rt>[0-9.]+)% of its CPU with a 20% budget, fair thread (?<fair>[0-9.]+)%$")]
    private static partial Regex RealTime();
}
