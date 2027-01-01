using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The Process, Input, Time and Console subsystems (#56) on every architecture with 4 CPUs. Init starts Name and Process
/// itself and everything else through Process: ApiNative and its sample app, then Input, Time and Console, then
/// subsystem-tests with a capability to each. subsystem-tests starts, grants to, waits for and kills children through
/// Process. It feeds Input as a source and reads it as a subscriber, sets and reads UTC through Time, and writes and reads
/// lines through Console. Then Init stops every service and ends cleanly.
/// </summary>
public sealed class SubsystemTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    // What Init gives each subsystem (#59), in grant order: the list in wiki page Least-privilege.
    private static readonly (string Service, string Holds)[] Grants =
    [
        ("name", "endpoint(receive,send,duplicate,transfer)"),
        ("process", "endpoint(receive)"),
        ("api-native", "endpoint(receive,send,duplicate,transfer) endpoint(send) endpoint(send)"),
        ("log", "endpoint(receive,send,duplicate,transfer) hardware-root(read) endpoint(send)"),
        ("config", "endpoint(receive,send,duplicate,transfer) endpoint(send)"),
        ("input", "endpoint(receive) endpoint(send)"),
        ("time", "endpoint(receive) endpoint(send) endpoint(send)"),
        ("console", "endpoint(receive) endpoint(send) endpoint(send)"),
        ("package", "endpoint(receive) endpoint(send) endpoint(send) endpoint(send) endpoint(send) endpoint(send) endpoint(send)"),
        ("device", "endpoint(receive,send,duplicate,transfer) endpoint(send) hardware-root(manage,duplicate) endpoint(send) endpoint(send) endpoint(send)"),
    ];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ProcessInputTimeAndConsoleServeTheirClients(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: CapabilityTests.FourCpus, scenario: "subsystems");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} subsystems did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);

        foreach (var service in new[] { "process", "api-native", "input", "time", "console", "subsystem-tests" })
            Assert.True(SerialOutput.HasLine(lines, "user init: started " + service), $"{arch}: Init did not start {service}.\n{result.Transcript}");
        foreach (var passed in new[]
        {
            "Process started, granted to, waited for and killed children, and refused the rest",
            "Input gave US and UK characters, Caps Lock, repeat, acceleration and a bounded queue",
            "Time kept monotonic time, and UTC once a source set it",
            "Console wrote through the debug log and a device, and read a typed line",
            "Console keeps apps apart",
        })
        {
            Assert.True(SerialOutput.HasLine(lines, "user subsystem-tests: " + passed), $"{arch}: {passed} failed.\n{result.Transcript}");
        }

        Assert.True(SerialOutput.HasLine(lines, "user .*: console-test: hello through the debug log"), $"{arch}: Console's write did not reach the log.\n{result.Transcript}");

        // Least privilege (#59): each subsystem starts with exactly Init's list (wiki page Least-privilege), and an
        // app with only what its signed manifest declares and policy allows.
        foreach (var (service, holds) in Grants)
        {
            Assert.True(lines.Contains($"user {service}: holds {holds}"),
                $"{arch}: {service} did not start with exactly {holds}.\n{result.Transcript}");
        }

        foreach (var expected in new[]
        {
            "user policy-app: holds only what its manifest declares, and Time works",
            "user api-native: greedy-app is refused by policy: it asks for 1024 MiB, over the 64 MiB an app may have",
            "user process: refused to start tampered-app: the manifest does not match the record",
            "user init: apps start with only what their signed manifest declares and policy allows",
        })
        {
            Assert.True(SerialOutput.HasLine(lines, expected), $"{arch}: no line '{expected}'.\n{result.Transcript}");
        }
        foreach (var service in new[] { "subsystem-tests", "console", "time", "input", "api-native", "process", "name" })
            Assert.True(SerialOutput.HasLine(lines, $"user init: {service} exited with status 0"), $"{arch}: {service} did not end cleanly.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "init exited with status 0"), $"{arch}: Init did not exit cleanly.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{arch}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
