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

    [GeneratedRegex(@"^ipc-pingpong: (?<ns>[0-9]+) ns per Call/ReplyRecv round trip over [0-9]+ round trips$")]
    private static partial Regex TimingLine();
}
