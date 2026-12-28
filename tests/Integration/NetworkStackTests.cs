using System.Text.RegularExpressions;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The Network subsystem (#88) on QEMU's own networks, one for each kind of card. Each has a DHCP server, a router for IPv6, a host that answers
/// pings, and a TFTP server. They are not restricted, as QEMU then drops UDP over IPv6, but the guest talks to nobody else. network-tests in the
/// guest does the checks, and says when the test is to pull the USB adapter out.
/// </summary>
public sealed class NetworkStackTests
{
    private const int FileBytes = 100_000;

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task EveryCardGetsAnAddressAndReachesTheHost(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var files = Directory.CreateTempSubdirectory("dk-tftp-");
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(files.FullName, "file"), [.. Enumerable.Range(0, FileBytes).Select(i => (byte)((i * 7) + (i >> 8)))], cancellation);
            var socket = Qmp.NewSocketPath();
            string[] devices =
            [
                .. Enumerable.Range(0, 3).SelectMany(i => (string[])["-netdev", $"user,id=net{i},net=10.0.{11 + i}.0/24,restrict=off,ipv6-prefix=fd00:{11 + i}::,tftp={files.FullName}"]),
                "-device", "virtio-net-pci-non-transitional,netdev=net0", "-device", "e1000e,netdev=net1",
                "-device", "qemu-xhci,id=usb", "-device", "usb-net,id=card,bus=usb.0,port=1,netdev=net2",
            ];
            await using var qemu = Qemu.StartTestImage(arch, qemuArguments: [.. CapabilityTests.FourCpus, .. Qmp.Arguments(socket), .. devices], scenario: "network-stack");
            await using var qmp = await Qmp.ConnectAsync(socket, Qemu.BootTimeout, cancellation);
            await SeeAsync("user network-tests: every card has its address and reaches the host, also with a new driver");
            await qmp.AskToUnplugAsync("card", cancellation);
            await SeeAsync("user network-tests: the adapter's interface is gone");
            await qmp.PlugInUsbCardAsync("usb-net", "card", "usb.0", "1", "net2", cancellation);
            await SeeAsync("user network-tests: the adapter's interface came back");

            var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
            Assert.False(result.TimedOut, $"{arch}: the network-stack scenario did not finish.\n{result.Transcript}");
            var lines = SerialOutput.Lines(result.StandardOutput);
            foreach (var expected in new[] { "user network: holds endpoint\\(receive\\) endpoint\\(send\\) endpoint\\(send\\)", "user network-tests: a restarted Network has its addresses again", "user network: stopped", "init exited with status 0" })
                Assert.True(SerialOutput.HasLine(lines, expected), $"{arch}: no line '{expected}'.\n{result.Transcript}");
            // Of the two addresses in the router's network one stays when Network is started again, and one does not.
            var addresses = Regex.Matches(result.StandardOutput, "user network-tests: virtio-net has ([0-9a-f]+)").Select(match => match.Groups[1].Value).ToArray();
            Assert.Equal(4, addresses.Length);
            Assert.Single(addresses[..2].Intersect(addresses[2..]));
            Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");

            async Task SeeAsync(string line) =>
                Assert.True(await qemu.WaitForLinesAsync(line, 1, Qemu.BootTimeout, cancellation), $"{arch}: no line '{line}'.\n{qemu.OutputSoFar}");
        }
        finally
        {
            files.Delete(recursive: true);
        }
    }
}
