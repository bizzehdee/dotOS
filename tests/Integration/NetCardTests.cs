using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The drivers of network cards (#87) on QEMU's. The test is at the other end of the cable and sends every frame back; device-tests (NetChecks) in the
/// guest compares what comes back with what it sent, has each driver killed and reloaded, and says when the test is to pull its card out.
/// </summary>
public sealed class NetCardTests
{
    private const int HeaderBytes = 14;
    private const int Longest = 1514;
    private const int FirstSlot = 0x10;
    private static readonly (string Driver, string Device, bool IsUsb)[] Cards =
        [("virtio-net", "virtio-net-pci-non-transitional", false), ("e1000e", "e1000e", false), ("usb-net", "usb-net", true)];

    public static TheoryData<string, IommuKind> Machines => Iommu.WithAndWithout;

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task EveryFrameGoesBothWays(string arch, IommuKind iommu)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var cables = Cards.Select(_ => new Cable()).ToArray();
        try
        {
            var socket = Qmp.NewSocketPath();
            // QEMU 10.2.1's RISC-V IOMMU takes a device's number when the machine is made. Behind a port that is before the bus has one, so the card
            // would be known by a wrong one for good.
            var isLate = arch == "riscv64" && iommu != IommuKind.None;
            string[] devices =
            [
                "-device", "qemu-xhci,id=usb",
                .. Cards.SelectMany((card, i) => card.IsUsb ? (string[])
                [
                    "-netdev", $"stream,id=cable{i},server=off,addr.type=inet,addr.host=127.0.0.1,addr.port={cables[i].Port}",
                    "-device", $"{card.Device},id=card{i},bus=usb.0,port=1,netdev=cable{i}",
                ] : (string[])
                [
                    "-device", $"pcie-root-port,id=slot{i},chassis={i + 1},slot={i + 1},addr=0x{FirstSlot + i:x}",
                    "-netdev", $"stream,id=cable{i},server=off,addr.type=inet,addr.host=127.0.0.1,addr.port={cables[i].Port}",
                    .. isLate ? (string[])[] : ["-device", Iommu.Device($"{card.Device},id=card{i},bus=slot{i},netdev=cable{i}", iommu)],
                ]),
            ];
            await using var qemu = Qemu.StartTestImage(arch, qemuArguments: [.. CapabilityTests.FourCpus, .. Qmp.Arguments(socket), .. devices], scenario: "network", iommu: iommu);
            await using var qmp = await Qmp.ConnectAsync(socket, Qemu.BootTimeout, cancellation);
            for (var i = 0; i < Cards.Length; i++)
            {
                var (driver, device, isUsb) = Cards[i];
                if (isLate && !isUsb)
                {
                    await SeeAsync($"user pci: port 0:{FirstSlot + i}\\.0 is empty.*");
                    await qmp.PlugInCardAsync(device, $"card{i}", $"slot{i}", $"cable{i}", iommu, cancellation);
                }

                // The machine for riscv64 has no message interrupts.
                await SeeAsync($"user {driver}: device [0-9]+: MTU 1500{(arch == "riscv64" && !isUsb ? ", polled" : "")}");
                await SeeAsync($"user device-tests: {driver}: every frame came back, also after it was killed and reloaded");
                await qmp.AskToUnplugAsync($"card{i}", cancellation);
                await SeeAsync($"user device-tests: {driver}: the card is gone");
                while (await qmp.HasDeviceAsync($"card{i}", cancellation))
                    await Task.Delay(50, cancellation);
                await (isUsb ? qmp.PlugInUsbCardAsync(device, $"card{i}", "usb.0", "1", $"cable{i}", cancellation)
                    : qmp.PlugInCardAsync(device, $"card{i}", $"slot{i}", $"cable{i}", iommu, cancellation));
                await SeeAsync($"user device-tests: {driver}: the card came back");
            }

            var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
            Assert.False(result.TimedOut, $"{arch}: the network scenario did not finish.\n{result.Transcript}");
            var lines = SerialOutput.Lines(result.StandardOutput);
            Assert.True(SerialOutput.HasLine(lines, "user device-tests: every network card works") && SerialOutput.HasLine(lines, "init exited with status 0"), $"{arch}:\n{result.Transcript}");
            // The card's address is the machine's, and not for the log (#245). QEMU's begin like this.
            Assert.DoesNotContain("52:54:00", result.StandardOutput, StringComparison.OrdinalIgnoreCase);
            Iommu.AssertQuiet(arch, iommu, result.StandardOutput, until: "ended unexpectedly; restarting it");
            Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
            // Four times: at first, killed, reloaded and plugged in again. A card may fill a short frame up.
            Assert.All(cables, cable => Assert.All(Enumerable.Range(60, Longest - 59), length => Assert.True(cable.Seen[length] >= 4, $"{arch}: {cable.Seen[length]} frames of {length} bytes")));

            async Task SeeAsync(string line) =>
                Assert.True(await qemu.WaitForLinesAsync(line, 1, Qemu.BootTimeout, cancellation), $"{arch}: no line '{line}'.\n{qemu.OutputSoFar}");
        }
        finally
        {
            foreach (var cable in cables)
                await cable.DisposeAsync();
        }
    }

    /// <summary>The other end: QEMU's stream has each frame behind its length, the high byte first.</summary>
    private sealed class Cable : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _end = new();
        private readonly Task _work;

        public Cable()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _work = Task.Run(RunAsync);
        }

        public int Port { get; }

        /// <summary>How many frames of each length came.</summary>
        public int[] Seen { get; } = new int[65536];

        public async ValueTask DisposeAsync()
        {
            await _end.CancelAsync();
            _listener.Stop();
            await _work;
            _end.Dispose();
        }

        private async Task RunAsync()
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(_end.Token);
                client.NoDelay = true;
                await using var stream = client.GetStream();
                var all = new byte[4 + 65536];
                while (true)
                {
                    await stream.ReadExactlyAsync(all.AsMemory(0, 4), _end.Token);
                    var length = BinaryPrimitives.ReadInt32BigEndian(all);
                    await stream.ReadExactlyAsync(all.AsMemory(4, length), _end.Token);
                    Seen[length]++;
                    Turn(all.AsSpan(4, length));
                    await stream.WriteAsync(all.AsMemory(0, 4 + length), _end.Token);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
            {
                // The machine or the test has ended.
            }
        }

        private static void Turn(Span<byte> frame)
        {
            for (var i = 0; i < 6; i++)
                (frame[i], frame[i + 6]) = (frame[i + 6], frame[i]);
            foreach (ref var b in frame[HeaderBytes..])
                b = (byte)~b;
        }
    }
}
