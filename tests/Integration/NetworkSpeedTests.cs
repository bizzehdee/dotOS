using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// How fast TCP goes over virtio-net (#88), to a server in the test and from it, through QEMU's user network. It asks for no speed, which is the host's as much as the
/// system's; the output has the figures.
/// </summary>
public sealed class NetworkSpeedTests
{
    private const int Bytes = 32 * 1024 * 1024;

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ThroughputIsMeasured(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        _ = ServeAsync(server);
        var files = Directory.CreateTempSubdirectory("dk-tftp-");
        try
        {
            // Where the guest finds the server on its network's host.
            var port = ((IPEndPoint)server.LocalEndpoint).Port;
            await File.WriteAllBytesAsync(Path.Combine(files.FullName, "port"), [(byte)port, (byte)(port >> 8)], cancellation);
            string[] devices = ["-netdev", $"user,id=net0,net=10.0.11.0/24,tftp={files.FullName}", "-device", "virtio-net-pci-non-transitional,netdev=net0"];
            await using var qemu = Qemu.StartTestImage(arch, qemuArguments: [.. CapabilityTests.FourCpus, .. devices], scenario: "network-speed");
            var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
            Assert.False(result.TimedOut, $"{arch}: the network-speed scenario did not finish.\n{result.Transcript}");
            var figures = Regex.Matches(result.StandardOutput, "KiB/s (sent|received):( [0-9]+)+");
            Assert.True(figures.Count == 2 && result.ExitCode == Qemu.SuccessExitCode, $"{arch}: no figures.\n{result.Transcript}");
            foreach (Match figure in figures)
                TestContext.Current.TestOutputHelper?.WriteLine($"{arch}: {figure.Value}");
        }
        finally
        {
            files.Delete(recursive: true);
        }
    }

    private static async Task ServeAsync(TcpListener server)
    {
        try
        {
            while (true)
                _ = AnswerAsync(await server.AcceptTcpClientAsync());
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            // The test is over.
        }
    }

    private static async Task AnswerAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var buffer = new byte[65536];
                await stream.ReadExactlyAsync(buffer.AsMemory(0, 1));
                var isWanted = buffer[0] == 2;              // the guest is to receive
                if (isWanted)
                {
                    for (var left = Bytes; left > 0; left -= buffer.Length)
                        await stream.WriteAsync(buffer);
                    client.Client.Shutdown(SocketShutdown.Send);
                }

                while (await stream.ReadAsync(buffer) != 0)
                {
                }

                if (!isWanted)
                    await stream.WriteAsync(buffer.AsMemory(0, 1));
            }
            catch (Exception e) when (e is IOException or SocketException)
            {
                // The guest says what it missed.
            }
        }
    }
}
