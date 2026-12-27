using System.Globalization;
using System.Text.RegularExpressions;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// IPC between two processes (#35): messages with every word, badges, replies, a capability transfer and its revocation
/// across processes, refused calls; and the ping-pong benchmark, whose round-trip time is recorded per architecture.
/// Scheduling-context lending (#39): how the caller's entity changed hands in the benchmark, the benchmark with every call's
/// hand-over deferred, nested calls charged to their client, and a loan coming back from a server that exits. Death
/// handling (#40): calls to a dead server, a dropped reply, and a killed process's waits and recalled loans.
/// </summary>
public sealed partial class IpcTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task MessagesRepliesAndCapabilitiesCrossProcesses(string arch) =>
        await CapabilityTests.RunAsync(arch, "user-ipc", "ipc: words, badge, replies and a capability crossed processes, its revoke reached the server");

    // With both threads on one CPU after the first call, every Call and every ReplyRecv should switch straight to the other
    // thread (#39); the bound leaves room for a timer or balancing pass moving one of them.
    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task PingPongRoundTripsAreTimed(string arch)
    {
        var (lines, transcript) = await RunPingPongAsync(arch, "ipc-pingpong");
        var roundTrips = RoundTrips(lines, arch, transcript);
        var handOvers = HandOvers(lines, "ipc-pingpong", arch, transcript);
        var nanoseconds = TimingLine().Match(lines.First(l => TimingLine().IsMatch(l))).Groups["ns"].Value;
        TestContext.Current.SendDiagnosticMessage($"{arch}: {nanoseconds} ns per round trip, {handOvers.Direct} direct hand-overs");
        Assert.True(handOvers.Direct * 10 >= roundTrips * 2 * 9,
            $"{arch}: only {handOvers.Direct} of {roundTrips * 2} hand-overs were direct.\n{transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task PingPongWithEveryCallDeferredStaysCorrect(string arch)
    {
        var (lines, transcript) = await RunPingPongAsync(arch, "ipc-pingpong-deferred");
        var roundTrips = RoundTrips(lines, arch, transcript);
        var handOvers = HandOvers(lines, "ipc-pingpong", arch, transcript);

        // A call counts as a round trip when it is delivered, but as deferred only once its caller has switched out, so the
        // window can end with the client's one call in flight delivered and not yet published.
        Assert.True(handOvers.Deferred >= roundTrips - 1, $"{arch}: only {handOvers.Deferred} of {roundTrips} calls were deferred.\n{transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task NestedCallsRunInTheClientsTime(string arch)
    {
        var lines = await RunLendingAsync(arch, "user-lend", "user kernel-tests: lend: every nested call was answered", "user-lend: the calls ran in the client's time");
        TestContext.Current.SendDiagnosticMessage($"{arch}: {lines.First(l => l.StartsWith("user-lend: run time", StringComparison.Ordinal))}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ACallEndsWithPeerDiedWhenItsServerExits(string arch) =>
        await RunLendingAsync(arch, "user-lend-exit", "user kernel-tests: lend-exit: the call ended with PeerDied",
            "user-lend-exit: the caller's entity came back and its call ended with PeerDied");

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task CallsToADeadServerAndADroppedReplyEndWithPeerDied(string arch)
    {
        var lines = await RunLendingAsync(arch, "user-peer-died",
            "user kernel-tests: peer-died: the queued call ended with PeerDied, its memory object came back intact, later calls failed at once",
            "user-peer-died: calls to a dead server and a dropped reply ended with PeerDied");
        Assert.True(SerialOutput.HasLine(lines, Regex.Escape("user kernel-tests: drop: the dropped reply ended its call with PeerDied, the other call was answered")),
            $"{arch}: the dropped reply was not reported.");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AKilledProcessEndsOutOfEveryWaitAndItsLoansAreRecalled(string arch)
    {
        var lines = await RunLendingAsync(arch, "user-kill", "user kernel-tests: death-server: released, its reply to the killed caller dropped",
            "user-kill: the killed client ended, both calls were recalled, and no frame leaked");
        Assert.False(SerialOutput.HasLine(lines, "user kernel-tests: death-client: .* returned"), $"{arch}: a killed thread ran on after its wait.");
    }

    // #145: a caller killed between leaving the queue and lending its entity was freed while the server still used it.
    // One CPU is what found it: the returned loan's owner takes the CPU from the server at just that point.
    [Theory]
    [InlineData("x64", "1")]
    [InlineData("x64", "4")]
    [InlineData("arm64", "1")]
    [InlineData("arm64", "4")]
    [InlineData("riscv64", "1")]
    [InlineData("riscv64", "4")]
    public async Task ClientsKilledInABusyServersQueueAreNeverUsedAfterTheyAreFreed(string arch, string cpus)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: ["-smp", cpus], scenario: "user-kill-storm");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} user-kill-storm did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);
        Assert.True(SerialOutput.HasLine(lines, "user-kill-storm: every client killed in the server's queue ended, and the server carried on"),
            $"{arch}: user-kill-storm failed.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    // #157: a caller killed while its server was between taking its entity and queueing it left the entity in two run queues.
    // The scenario holds the server there, so without the fix every run with four CPUs hangs or panics.
    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task ACallerKilledWhileItsServerTakesItsEntityGetsItBackOnce(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: ["-smp", "4"], scenario: "user-kill-lend");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} user-kill-lend did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    // #170: the client at the start of a chain of calls was killed as the last server had answered the one before it, which then never ran again.
    // The scenario holds the last server there.
    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task AServerRunsOnWhenItsClientIsKilledAsItsOwnCallIsAnswered(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: ["-smp", "4"], scenario: "user-kill-chain");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} user-kill-chain did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    private static async Task<(IReadOnlyList<string> Lines, string Transcript)> RunPingPongAsync(string arch, string scenario)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: ["-smp", "4"], scenario: scenario);
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} {scenario} did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: pingpong: every reply was the request plus one"),
            $"{arch}: a round trip failed.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{arch}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
        return (lines, result.Transcript);
    }

    // Two CPUs: user-lend pins its client to CPU 0 and its servers to CPU 1; user-kill recalls from a server on another CPU.
    private static async Task<IReadOnlyList<string>> RunLendingAsync(string arch, string scenario, string userLine, string kernelLine)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: ["-smp", "2"], scenario: scenario);
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} {scenario} did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);
        Assert.True(SerialOutput.HasLine(lines, Regex.Escape(userLine)), $"{arch}: {scenario}'s programs did not report success.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, Regex.Escape(kernelLine)), $"{arch}: {scenario} did not report success.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{arch}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
        return lines;
    }

    private static long RoundTrips(IReadOnlyList<string> lines, string arch, string transcript)
    {
        var timing = lines.Select(l => TimingLine().Match(l)).FirstOrDefault(m => m.Success);
        Assert.True(timing is not null, $"{arch}: no round-trip time.\n{transcript}");
        return long.Parse(timing!.Groups["trips"].Value, CultureInfo.InvariantCulture);
    }

    private static (long Direct, long Placed, long Deferred, long Taken) HandOvers(
        IReadOnlyList<string> lines, string scenario, string arch, string transcript)
    {
        var match = lines.Select(l => HandOverLine().Match(l)).FirstOrDefault(m => m.Success && m.Groups["scenario"].Value == scenario);
        Assert.True(match is not null, $"{arch}: no hand-over counts.\n{transcript}");
        long Count(string name) => long.Parse(match!.Groups[name].Value, CultureInfo.InvariantCulture);
        return (Count("direct"), Count("placed"), Count("deferred"), Count("taken"));
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task NotificationsCarryEverySignalWithItsBadge(string arch) =>
        await CapabilityTests.RunAsync(arch, "user-notify", "notify: every signal arrived with its badge");

    /// <summary>
    /// The serial port's receive interrupt reaches a user process as a notification (#36): the test types once the process
    /// says it waits, as the M4 serial-receive test does.
    /// </summary>
    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AnInterruptArrivesAsANotification(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: ["-smp", "4"], scenario: "user-irq", interactive: true);
        var waiting = await qemu.WaitForLineAsync("user kernel-tests: irq: waiting", Qemu.BootTimeout, cancellation);
        if (waiting)
            await qemu.WriteInputAsync("x\n");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
        Assert.True(waiting, $"{arch}: the process never waited for the interrupt.\n{result.Transcript}");
        Assert.False(result.TimedOut, $"{arch} user-irq did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: irq: the interrupt arrived as notification bit 2"),
            $"{arch}: the interrupt did not arrive as the bound bit.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user-irq: [1-9][0-9]* interrupts on line [0-9]+ delivered as notifications"),
            $"{arch}: no interrupt was delivered.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task MemoryObjectsMoveWithTheirContentsAndLeaveTheSender(string arch) =>
        await CapabilityTests.RunAsync(arch, "user-memory", "memory: sized by CapInfo, moved with its contents, gone from the sender, fresh pages zero");

    [GeneratedRegex(@"^ipc-pingpong: (?<ns>[0-9]+) ns per Call/ReplyRecv round trip over (?<trips>[0-9]+) round trips$")]
    private static partial Regex TimingLine();

    [GeneratedRegex(@"^(?<scenario>[a-z-]+): hand-overs (?<direct>[0-9]+) direct, (?<placed>[0-9]+) placed, (?<deferred>[0-9]+) deferred, (?<taken>[0-9]+) taken$")]
    private static partial Regex HandOverLine();
}
