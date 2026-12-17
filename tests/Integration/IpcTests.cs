using System.Text.RegularExpressions;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// IPC between two processes (#35): messages with every word, badges, replies, a capability transfer and its revocation
/// across processes, refused calls; and the ping-pong benchmark, whose round-trip time is recorded per architecture.
/// </summary>
public sealed partial class IpcTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task MessagesRepliesAndCapabilitiesCrossProcesses(string arch) =>
        await CapabilityTests.RunAsync(arch, "user-ipc", "ipc: words, badge, replies and a capability crossed processes, its revoke reached the server");

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task PingPongRoundTripsAreTimed(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: ["-smp", "4"], scenario: "ipc-pingpong");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} ipc-pingpong did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);
        var timing = lines.Select(l => TimingLine().Match(l)).FirstOrDefault(m => m.Success);
        Assert.True(timing is not null, $"{arch}: no round-trip time.\n{result.Transcript}");
        TestContext.Current.SendDiagnosticMessage($"{arch}: {timing!.Groups["ns"].Value} ns per round trip");
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: pingpong: every reply was the request plus one"),
            $"{arch}: a round trip failed.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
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
        await CapabilityTests.RunAsync(arch, "user-memory", "memory: moved with its contents, gone from the sender, fresh pages zero");

    [GeneratedRegex(@"^ipc-pingpong: (?<ns>[0-9]+) ns per Call/ReplyRecv round trip over [0-9]+ round trips$")]
    private static partial Regex TimingLine();
}
