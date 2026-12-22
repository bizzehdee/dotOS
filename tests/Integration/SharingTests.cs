using System.Net;
using System.Net.Sockets;
using System.Text;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// Two virtio consoles on one driver instance, and two client processes with a session each on one of them (#150). The test
/// holds both far ends and says when each step happens (device-tests, SharingChecks).
/// </summary>
public sealed class SharingTests
{
    private const int LinesFromEach = 50;
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(90);

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task OneInstanceServesTwoDevicesAndOneDeviceTwoClients(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var socket = Qmp.NewSocketPath();
        int[] ports = [FreeLoopbackPort(), FreeLoopbackPort()];
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: [.. Console(0, ports[0]), .. Console(1, ports[1]), .. Qmp.Arguments(socket)], scenario: "sharing");
        await using var qmp = await Qmp.ConnectAsync(socket, StepTimeout, cancellation);
        // QEMU listens on both before it answers QMP, and the guest is still booting.
        using var one = await FarEnd.ConnectAsync(ports[0], cancellation);
        using var other = await FarEnd.ConnectAsync(ports[1], cancellation);

        foreach (var end in new[] { one, other })
        {
            await See(() => end.Lines.Length >= 1, "a device's name");
            Assert.Matches("^this is virtio-console\\.[01]$", end.Lines[0]);
            await end.SendAsync("hello " + end.Lines[0]["this is ".Length..] + "\n");
        }

        Assert.NotEqual(one.Lines[0], other.Lines[0]);
        var (shared, idle) = one.Lines[0].EndsWith(".0", StringComparison.Ordinal) ? (one, other) : (other, one);

        await See(() => From(shared, "first").Length >= LinesFromEach && From(shared, "second").Length >= LinesFromEach, "lines from both clients");
        await shared.SendAsync("first close\n");
        await See(() => qemu.CountLines("user device-tests: second: first has closed its session") == 1, "the first client's end");
        await shared.SendAsync("second still there?\n");
        await See(() => shared.Lines.Contains("second is still there"), "the second client's answer");

        var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
        Assert.False(result.TimedOut, $"{arch}: the sharing scenario did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);
        Assert.True(SerialOutput.HasLine(lines, "user device-tests: one virtio-console serves two devices, each with its own far end"), $"{arch}: device-tests failed.\n{result.Transcript}");
        Assert.True(qemu.CountLines("user device: started virtio-console .*") == 1, $"{arch}: not exactly one instance.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "init exited with status 0"), $"{arch}: Init did not exit cleanly.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");

        // Each client's lines whole, in order and complete, and nothing else on either device.
        var first = From(shared, "first");
        var second = From(shared, "second");
        Assert.Equal(Enumerable.Range(0, first.Length).Select(i => $"first {i}"), first);
        Assert.Equal(Enumerable.Range(0, second.Length).Select(i => $"second {i}"), second);
        Assert.Equal(1 + first.Length + second.Length + 1, shared.Lines.Length);
        Assert.Equal(["this is virtio-console.1"], idle.Lines);

        async Task See(Func<bool> condition, string what)
        {
            var deadline = DateTime.UtcNow + StepTimeout;
            while (!condition())
            {
                Assert.True(DateTime.UtcNow < deadline && !qemu.HasExited,
                    $"{arch}: never saw {what}.\none: {one.Tail}\nother: {other.Tail}\n{qemu.OutputSoFar}");
                await Task.Delay(20, cancellation);
            }
        }
    }

    // A client's numbered lines.
    private static string[] From(FarEnd end, string client) =>
        [.. end.Lines.Where(line => line.StartsWith(client + " ", StringComparison.Ordinal) && char.IsAsciiDigit(line[^1]))];

    private static string[] Console(int index, int port) =>
    [
        "-chardev", $"socket,id=dkstream{index},host=127.0.0.1,port={port},server=on,wait=off",
        "-device", $"virtio-serial-pci,id=dkserial{index},disable-legacy=on",
        "-device", $"virtconsole,chardev=dkstream{index},bus=dkserial{index}.0",
    ];

    private static int FreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>The host's end of a virtio console: everything the guest sent, and a way to answer.</summary>
    private sealed class FarEnd : IDisposable
    {
        private const string Greeting = "this is ";

        private readonly TcpClient _client = new();
        private readonly StringBuilder _received = new();

        /// <summary>The finished lines so far, from the device's name on: UEFI firmware prints its own console here before the kernel starts.</summary>
        public string[] Lines
        {
            get
            {
                lock (_received)
                {
                    var text = _received.ToString();
                    var start = text.IndexOf(Greeting, StringComparison.Ordinal);
                    return start < 0 ? [] : text[start..].Split('\n')[..^1];
                }
            }
        }

        public string Tail => string.Join(" | ", Lines.TakeLast(5));

        public static async Task<FarEnd> ConnectAsync(int port, CancellationToken cancellation)
        {
            var end = new FarEnd();
            await end._client.ConnectAsync(IPAddress.Loopback, port, cancellation);
            _ = end.ReceiveAsync();
            return end;
        }

        public async Task SendAsync(string text) => await _client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(text));

        public void Dispose() => _client.Dispose();

        private async Task ReceiveAsync()
        {
            var buffer = new byte[4096];
            try
            {
                int count;
                while ((count = await _client.GetStream().ReadAsync(buffer)) > 0)
                {
                    lock (_received)
                        _received.Append(Encoding.Latin1.GetString(buffer, 0, count));
                }
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException)
            {
                // QEMU ended, or the test did.
            }
        }
    }
}
