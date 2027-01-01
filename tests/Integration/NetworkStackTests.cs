using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using DotOS.Tests.Analyzers.Tls;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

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
            // What the guest sends to its network's host arrives here.
            using var server4 = new EchoServer(IPAddress.Loopback);
            using var server6 = new EchoServer(IPAddress.IPv6Loopback);
            await File.WriteAllBytesAsync(Path.Combine(files.FullName, "ports"), [(byte)server4.Port, (byte)(server4.Port >> 8), (byte)server6.Port, (byte)(server6.Port >> 8)], cancellation);
            var servedPort = FreeLoopbackPort();
            var socket = Qmp.NewSocketPath();
            string[] devices =
            [
                .. Enumerable.Range(0, 3).SelectMany(i => (string[])["-netdev", $"user,id=net{i},net=10.0.{11 + i}.0/24,restrict=off,ipv6-prefix=fd00:{11 + i}::,tftp={files.FullName}{(i == 0 ? $",hostfwd=tcp:127.0.0.1:{servedPort}-:7000" : string.Empty)}"]),
                "-device", "virtio-net-pci-non-transitional,netdev=net0", "-device", "e1000e,netdev=net1",
                "-device", "qemu-xhci,id=usb", "-device", "usb-net,id=card,bus=usb.0,port=1,netdev=net2",
            ];
            await using var qemu = Qemu.StartTestImage(arch, qemuArguments: [.. CapabilityTests.FourCpus, .. Qmp.Arguments(socket), .. devices], scenario: "network-stack");
            await using var qmp = await Qmp.ConnectAsync(socket, Qemu.BootTimeout, cancellation);
            await SeeAsync("user network-tests: waits for a connection");
            await ExchangeAsync(servedPort, cancellation);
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

    /// <summary>#90: network-app has the permission in its manifest; policy-app, which has not, is in the tests of the subsystems.</summary>
    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AnAppHasWhatItsManifestAndTheOwnerAllow(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var files = Directory.CreateTempSubdirectory("dk-tftp-");
        try
        {
            using var server = new EchoServer(IPAddress.Loopback);
            // For TLS (#253) its end is an authority that only the app is told of.
            var now = DateTimeOffset.UtcNow;
            using var root = new TestAuthority.Request("CN=R") { IsAuthority = true, From = now.AddDays(-1), Until = now.AddDays(30) }.Sign(null);
            using var certified = new TestAuthority.Request("CN=x") { Addresses = ["10.0.11.2"], From = now.AddDays(-1), Until = now.AddDays(30) }.Sign(root);
            using var secure = new EchoServer(IPAddress.Loopback, certified);
            byte[] ports = [(byte)server.Port, (byte)(server.Port >> 8), (byte)secure.Port, (byte)(secure.Port >> 8), .. BitConverter.GetBytes(now.ToUnixTimeSeconds()), .. root.Encoded];
            Assert.InRange(ports.Length, 0, 511);
            await File.WriteAllBytesAsync(Path.Combine(files.FullName, "ports"), ports, cancellation);
            var servedPort = FreeLoopbackPort();
            string[] devices = ["-netdev", $"user,id=net0,net=10.0.11.0/24,restrict=off,tftp={files.FullName},hostfwd=tcp:127.0.0.1:{servedPort}-:7000", "-device", "virtio-net-pci-non-transitional,netdev=net0"];
            await using var qemu = Qemu.StartTestImage(arch, qemuArguments: [.. CapabilityTests.FourCpus, .. devices], scenario: "network-app");
            // The second time it is a Network that was started again, and nobody was asked again.
            for (var times = 1; times <= 2; times++)
            {
                Assert.True(await qemu.WaitForLinesAsync("user network-app: waits for a connection", times, Qemu.BootTimeout, cancellation), $"{arch}: it did not listen.\n{qemu.OutputSoFar}");
                await ExchangeAsync(servedPort, cancellation);
            }

            var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
            Assert.False(result.TimedOut, $"{arch}: the network-app scenario did not finish.\n{result.Transcript}");
            var lines = SerialOutput.Lines(result.StandardOutput);
            foreach (var expected in new[] { "user network-app: reached the network", "user network-app: reached the network again after it was restarted", "user network-app: lost the network when it was blocked", "user init: the port of an app that ended is free", "init exited with status 0" })
                Assert.True(SerialOutput.HasLine(lines, expected), $"{arch}: no line '{expected}'.\n{result.Transcript}");
            // Once at first, and again after the block was taken back.
            foreach (var question in new[] { "May the app network-app talk to other programs on this machine\\?", "May the app network-app talk to the local network\\?", "May others on this machine or the local network connect to the app network-app, at TCP 7000\\?" })
                Assert.True(Regex.Count(result.StandardOutput, question) == 2, $"{arch}: not twice '{question}'.\n{result.Transcript}");
            Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
        }
        finally
        {
            files.Delete(recursive: true);
        }
    }

    // Sends a mebibyte into the guest, which sends it back.
    private static async Task ExchangeAsync(int port, CancellationToken cancellation)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, cancellation);
        var stream = client.GetStream();
        var data = new byte[1024 * 1024];
        new Random(88).NextBytes(data);
        var received = new MemoryStream();
        var receiving = stream.CopyToAsync(received, cancellation);
        await stream.WriteAsync(data, cancellation);
        client.Client.Shutdown(SocketShutdown.Send);
        await receiving.WaitAsync(Qemu.BootTimeout, cancellation);
        Assert.True(data.AsSpan().SequenceEqual(received.ToArray()), $"{received.Length} bytes came back from the guest, or others");
    }

    private static int FreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>Sends everything back, on the host's loopback interface alone.</summary>
    private sealed class EchoServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly TestAuthority? _certified;

        /// <param name="certified">Who it is over TLS; null for a plain one.</param>
        public EchoServer(IPAddress address, TestAuthority? certified = null)
        {
            _certified = certified;
            _listener = new TcpListener(address, 0);
            _listener.Start();
            _ = ServeAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public void Dispose() => _listener.Dispose();

        private async Task ServeAsync()
        {
            try
            {
                while (true)
                    _ = EchoAsync(await _listener.AcceptTcpClientAsync());
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                // The test is over.
            }
        }

        private async Task EchoAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    if (_certified != null)
                    {
                        await using var stream = new SslStream(client.GetStream());
                        await stream.AuthenticateAsServerAsync(_certified.Certificate.CopyWithPrivateKey((ECDsa)_certified.Key), false, SslProtocols.Tls13, false);
                        await stream.CopyToAsync(stream);
                        await stream.ShutdownAsync();
                        return;
                    }

                    await client.GetStream().CopyToAsync(client.GetStream());
                    client.Client.Shutdown(SocketShutdown.Send);
                }
                catch (Exception e) when (e is IOException or SocketException or AuthenticationException)
                {
                    // The guest says what it missed.
                }
            }
        }
    }
}
