using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The Device subsystem (#51) with QEMU's edu device and 4 CPUs. Device indexes the initrd's driver packages: the signed
/// edu-driver and test-driver go in; fixtures whose manifest was changed after signing, or that name another ABI or
/// architecture, are refused. device-tests, as a test bus, reports edu with its resources and a node no driver matches.
/// Device starts edu-driver through Process and grants it edu. edu-driver publishes edu, and device-tests opens sessions
/// and calls it. Then it has edu-driver crash (Device restarts it), reloaded, the node removed and the driver unloaded,
/// and checks that a caller without the role is refused.
/// </summary>
public sealed class DeviceTests
{
    private static readonly string[] Edu = ["-device", "edu,dma_mask=0xffffffffffffffff"];

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    // The boot timeout and the 30 s Device waits before stopping an idle instance (#57), with room for a loaded machine.
    private static readonly TimeSpan Timeout = Qemu.BootTimeout + TimeSpan.FromSeconds(90);

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task DeviceBindsSignedDriversToDevicesAndKeepsThemRunning(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: [.. CapabilityTests.FourCpus, .. Edu], scenario: "devices");
        var result = await qemu.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} devices did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);

        foreach (var expected in new[]
        {
            "user process: device: indexed edu-driver 0.1.0",
            "user process: device: indexed test-driver 0.1.0",
            "user process: device: refused drivers/fixture-tampered: the manifest does not match the record",
            "user process: device: refused drivers/fixture-abi: driver ABI 9.0 is not this system's",
            $"user process: device: refused drivers/fixture-arch: it is not built for {arch}",
            "user process: device: no driver for node 2 \\(pci:dead:beef\\)",
            "user process: device-tests: edu-driver drove edu through Device, with a session per client",
            "user process: device-tests: Device restarted edu-driver after it crashed and gave it edu again",
            "user process: device-tests: Reload ended edu-driver and gave a new instance edu again",
            "user process: device-tests: removing the node took edu away from edu-driver and its clients",
            "user process: edu-driver: removed device [0-9]+ by surprise",
            "user process: device-tests: a surprise removal ended edu's session with DeviceRemoved",
            "user process: edu-driver: removed device [0-9]+ in order",
            "user process: device-tests: an orderly removal ended edu's session with DeviceRemoved",
            "user process: device: stopping edu-driver, idle with no devices",
            "user process: device-tests: edu-driver stopped once it had no devices",
            "user process: device-tests: Unload ended edu-driver, and Device refused callers without the role",
            "user init: device-tests exited with status 0",
            "user init: device exited with status 0",
            "init exited with status 0",
        })
        {
            Assert.True(SerialOutput.HasLine(lines, expected), $"{arch}: no line '{expected}'.\n{result.Transcript}");
        }

        // Where the interrupt controller has MSIs, edu-driver waits on one; removal wakes it with DeviceRemoved (#57).
        if (SerialOutput.HasLine(lines, "user process: edu-driver: device [0-9]+ waits on its interrupt"))
        {
            Assert.True(SerialOutput.HasLine(lines, "user process: edu-driver: device [0-9]+'s interrupt wait ended with DeviceRemoved"),
                $"{arch}: removing edu did not wake its interrupt wait with DeviceRemoved.\n{result.Transcript}");
        }

        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{arch}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
