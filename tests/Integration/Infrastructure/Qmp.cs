using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DotOS.Tests.Integration.Infrastructure;

/// <summary>
/// A client for QEMU's machine protocol (QMP) over a Unix socket (#55), enough to type keys, move and click the mouse,
/// and take a screendump while a test image runs. Start QEMU with <see cref="Arguments"/>, then <see cref="ConnectAsync"/>.
/// </summary>
public sealed class Qmp : IAsyncDisposable
{
    private readonly Socket _socket;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;

    private Qmp(Socket socket)
    {
        _socket = socket;
        var stream = new NetworkStream(socket, ownsSocket: false);
        _reader = new StreamReader(stream, new UTF8Encoding(false));
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
    }

    /// <summary>A fresh socket path in the temporary folder, short enough for a Unix socket address.</summary>
    public static string NewSocketPath() => Path.Combine(Path.GetTempPath(), $"dk-qmp-{Guid.NewGuid():N}.sock");

    /// <summary>QEMU's arguments for a QMP server on <paramref name="socketPath"/> that does not wait for the client.</summary>
    public static string[] Arguments(string socketPath) => ["-qmp", $"unix:{socketPath},server=on,wait=off"];

    /// <summary>Connects once QEMU has made the socket, and leaves capability negotiation.</summary>
    public static async Task<Qmp> ConnectAsync(string socketPath, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken);
                var qmp = new Qmp(socket);
                await qmp.ReadMessageAsync(cancellationToken);                  // the greeting
                await qmp.ExecuteAsync("qmp_capabilities", null, cancellationToken);
                return qmp;
            }
            catch (SocketException) when (DateTime.UtcNow < deadline)
            {
                socket.Dispose();
                await Task.Delay(100, cancellationToken);
            }
        }
    }

    /// <summary>Presses and releases each key in turn (QEMU's QKeyCode names: <c>a</c>, <c>ret</c>…).</summary>
    public async Task TypeAsync(IEnumerable<string> keys, CancellationToken cancellationToken)
    {
        foreach (var key in keys)
        {
            await ExecuteAsync("send-key", new JsonObject { ["keys"] = new JsonArray(new JsonObject { ["type"] = "qcode", ["data"] = key }) }, cancellationToken);
            await Task.Delay(150, cancellationToken);                          // send-key holds each key 100 ms
        }
    }

    /// <summary>Presses keys together, such as ctrl and s.</summary>
    public async Task ChordAsync(CancellationToken cancellationToken, params string[] keys)
    {
        var together = new JsonArray([.. keys.Select(key => new JsonObject { ["type"] = "qcode", ["data"] = key })]);
        await ExecuteAsync("send-key", new JsonObject { ["keys"] = together }, cancellationToken);
        await Task.Delay(150, cancellationToken);
    }

    /// <summary>Presses the machine's power button once.</summary>
    public Task PowerButtonAsync(CancellationToken cancellationToken) => ExecuteAsync("system_powerdown", null, cancellationToken);

    /// <summary>Waits until the machine stops, and gives QEMU's reason: <c>guest-shutdown</c> or <c>guest-reset</c> when the system did it.</summary>
    public async Task<string> StopReasonAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var message = await ReadMessageAsync(cancellationToken);
            if ((string?)message["event"] == "SHUTDOWN")
                return (string?)message["data"]?["reason"] ?? string.Empty;
        }
    }

    /// <summary>Waits until the machine sleeps (#109), and wakes it.</summary>
    public async Task WakeWhenAsleepAsync(TimeSpan timeout, CancellationToken cancellationToken, Func<Task>? meanwhile = null)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        while ((string?)(await ReadMessageAsync(limit.Token))["event"] != "SUSPEND")
        {
        }

        if (meanwhile is not null)
            await meanwhile();
        await ExecuteAsync("system_wakeup", null, cancellationToken);
    }

    /// <summary>Writes a 16-bit I/O port as the machine's processor would.</summary>
    public Task WritePortAsync(ushort port, ushort value, CancellationToken cancellationToken) =>
        ExecuteAsync("human-monitor-command", new JsonObject { ["command-line"] = $"o/w 0x{port:x} 0x{value:x}" }, cancellationToken);

    /// <summary>What the machine's monitor reads at a physical address, registers too: <paramref name="words"/> of 32 bits, as it writes them.</summary>
    public async Task<string> ReadPhysicalAsync(ulong address, int words, CancellationToken cancellationToken) =>
        (string)(await ExecuteAsync("human-monitor-command", new JsonObject { ["command-line"] = $"xp /{words}wx 0x{address:x}" }, cancellationToken))!;

    /// <summary>Plugs a <paramref name="driver"/> device into <paramref name="bus"/> while the machine runs.</summary>
    public Task PlugInAsync(string driver, string id, string bus, CancellationToken cancellationToken) =>
        ExecuteAsync("device_add", new JsonObject { ["driver"] = driver, ["id"] = id, ["bus"] = bus }, cancellationToken);

    /// <summary>The same for a network card, whose cable is <paramref name="network"/>.</summary>
    public Task PlugInCardAsync(string driver, string id, string bus, string network, IommuKind iommu, CancellationToken cancellationToken)
    {
        var arguments = new JsonObject { ["driver"] = driver, ["id"] = id, ["bus"] = bus, ["netdev"] = network };
        if (iommu != IommuKind.None && driver.StartsWith("virtio-", StringComparison.Ordinal))
            arguments["iommu_platform"] = true;
        return ExecuteAsync("device_add", arguments, cancellationToken);
    }

    /// <summary>The same for a USB device, which is a high-speed one unless it is told to be older.</summary>
    public Task PlugInUsbAsync(string driver, string id, string bus, bool isFullSpeed, CancellationToken cancellationToken) =>
        ExecuteAsync("device_add", new JsonObject { ["driver"] = driver, ["id"] = id, ["bus"] = bus, ["usb_version"] = isFullSpeed ? 1 : 2 }, cancellationToken);

    /// <summary>The same on a certain port, such as <c>2</c>, or <c>2.3</c> for the third of the hub that is on the second.</summary>
    public Task PlugInUsbAtAsync(string driver, string id, string bus, string port, CancellationToken cancellationToken) =>
        ExecuteAsync("device_add", new JsonObject { ["driver"] = driver, ["id"] = id, ["bus"] = bus, ["port"] = port }, cancellationToken);

    /// <summary>The same for a network adapter with the other end <paramref name="network"/>.</summary>
    public Task PlugInUsbCardAsync(string driver, string id, string bus, string port, string network, CancellationToken cancellationToken) =>
        ExecuteAsync("device_add", new JsonObject { ["driver"] = driver, ["id"] = id, ["bus"] = bus, ["port"] = port, ["netdev"] = network }, cancellationToken);

    /// <summary>
    /// The same for a disk whose data is in the file <paramref name="path"/>. The first write to its sector <paramref name="failsOnceAt"/> fails.
    /// </summary>
    public async Task PlugInDiskAsync(string driver, string id, string bus, string path, int? failsOnceAt, IommuKind iommu, CancellationToken cancellationToken, string? port = null)
    {
        // Opened anew each time: QEMU 10.2.1 keeps an NVMe drive's block device after the drive was unplugged, and its lock on the file.
        var node = $"dk{Guid.NewGuid():N}"[..20];
        var file = new JsonObject { ["driver"] = "file", ["filename"] = path, ["locking"] = "off" };
        if (failsOnceAt is { } sector)
        {
            var error = new JsonObject { ["event"] = "none", ["iotype"] = "write", ["sector"] = sector, ["once"] = true };
            file = new JsonObject { ["driver"] = "blkdebug", ["image"] = file, ["inject-error"] = new JsonArray(error) };
        }

        await ExecuteAsync("blockdev-add", new JsonObject { ["driver"] = "raw", ["node-name"] = node, ["file"] = file }, cancellationToken);
        var arguments = new JsonObject { ["driver"] = driver, ["id"] = id, ["bus"] = bus, ["drive"] = node };
        if (port is not null)
            arguments["port"] = port;
        if (driver == "nvme")
            arguments["serial"] = id;
        else if (iommu != IommuKind.None && driver.StartsWith("virtio-", StringComparison.Ordinal))
            arguments["iommu_platform"] = true;
        await ExecuteAsync("device_add", arguments, cancellationToken);
    }

    /// <summary>A number that an object of the machine has as a property.</summary>
    public async Task<long> NumberAsync(string path, string property, CancellationToken cancellationToken) =>
        (long)(await ExecuteAsync("qom-get", new JsonObject { ["path"] = path, ["property"] = property }, cancellationToken))!;

    /// <summary>Writes 32 bits to an I/O port, as a CPU would.</summary>
    public async Task WritePort32Async(int port, uint value, CancellationToken cancellationToken) =>
        await ExecuteAsync("human-monitor-command", new JsonObject { ["command-line"] = $"o /w 0x{port:x} 0x{value:x}" }, cancellationToken);

    /// <summary>Where the machine's PCI configuration space is in its physical memory.</summary>
    public async Task<ulong> ConfigurationSpaceAsync(CancellationToken cancellationToken)
    {
        var tree = (string?)await ExecuteAsync("human-monitor-command", new JsonObject { ["command-line"] = "info mtree -f" }, cancellationToken) ?? "";
        var line = tree.Split('\n').First(line => line.Contains("pcie-mmcfg-mmio", StringComparison.Ordinal)).Trim();
        return Convert.ToUInt64(line[..line.IndexOf('-', StringComparison.Ordinal)], 16);
    }

    /// <summary>Asks the system to let go of a device, which QEMU then takes out.</summary>
    public Task AskToUnplugAsync(string id, CancellationToken cancellationToken) =>
        ExecuteAsync("device_del", new JsonObject { ["id"] = id }, cancellationToken);

    /// <summary>Whether the machine still has the device.</summary>
    public async Task<bool> HasDeviceAsync(string id, CancellationToken cancellationToken)
    {
        var devices = await ExecuteAsync("qom-list", new JsonObject { ["path"] = "/machine/peripheral" }, cancellationToken);
        return devices!.AsArray().Any(device => (string?)device!["name"] == id);
    }

    /// <summary>Relative pointer motion, y growing downwards.</summary>
    public Task MoveAsync(int dx, int dy, CancellationToken cancellationToken) =>
        SendEventsAsync([Event("rel", new JsonObject { ["axis"] = "x", ["value"] = dx }), Event("rel", new JsonObject { ["axis"] = "y", ["value"] = dy })], cancellationToken);

    /// <summary>A button (<c>left</c>, <c>right</c>, <c>middle</c>, <c>wheel-up</c>, <c>wheel-down</c>) pressed and released.</summary>
    public async Task ClickAsync(string button, CancellationToken cancellationToken)
    {
        await PressAsync(button, true, cancellationToken);
        await PressAsync(button, false, cancellationToken);
    }

    public Task PressAsync(string button, bool isDown, CancellationToken cancellationToken) =>
        SendEventsAsync([Event("btn", new JsonObject { ["down"] = isDown, ["button"] = button })], cancellationToken);

    /// <summary>The display as QEMU shows it, read back from a PPM screendump.</summary>
    public async Task<Screen> ScreendumpAsync(CancellationToken cancellationToken)
    {
        var path = Path.Combine(Path.GetTempPath(), $"dk-screen-{Guid.NewGuid():N}.ppm");
        try
        {
            await ExecuteAsync("screendump", new JsonObject { ["filename"] = path }, cancellationToken);
            return Screen.FromPpm(await File.ReadAllBytesAsync(path, cancellationToken));
        }
        finally
        {
            File.Delete(path);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _writer.DisposeAsync();
        _reader.Dispose();
        _socket.Dispose();
    }

    private Task SendEventsAsync(JsonArray events, CancellationToken cancellationToken) =>
        ExecuteAsync("input-send-event", new JsonObject { ["events"] = events }, cancellationToken);

    private static JsonObject Event(string type, JsonObject data) => new() { ["type"] = type, ["data"] = data };

    // Sends a command and returns its answer, skipping asynchronous events; an error answer fails the test.
    private async Task<JsonNode?> ExecuteAsync(string command, JsonObject? arguments, CancellationToken cancellationToken)
    {
        var message = new JsonObject { ["execute"] = command };
        if (arguments is not null)
            message["arguments"] = arguments;
        await _writer.WriteLineAsync(message.ToJsonString().AsMemory(), cancellationToken);
        while (true)
        {
            var answer = await ReadMessageAsync(cancellationToken);
            if (answer["error"] is { } error)
                throw new InvalidOperationException($"QMP {command} failed: {error.ToJsonString()}");
            if (answer.ContainsKey("return"))
                return answer["return"];
        }
    }

    private async Task<JsonObject> ReadMessageAsync(CancellationToken cancellationToken)
    {
        var line = await _reader.ReadLineAsync(cancellationToken) ?? throw new EndOfStreamException("QEMU closed its QMP socket");
        return JsonNode.Parse(line)?.AsObject() ?? throw new JsonException("QMP sent an empty message");
    }
}

/// <summary>A screendump's pixels.</summary>
public sealed class Screen
{
    private readonly byte[] _pixels;
    private readonly int _offset;

    private Screen(int width, int height, byte[] pixels, int offset)
    {
        Width = width;
        Height = height;
        _pixels = pixels;
        _offset = offset;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>The pixel at (<paramref name="x"/>, <paramref name="y"/>) as red, green and blue.</summary>
    public (byte Red, byte Green, byte Blue) At(int x, int y)
    {
        var at = _offset + 3 * (y * Width + x);
        return (_pixels[at], _pixels[at + 1], _pixels[at + 2]);
    }

    // A binary PPM (P6) with a maximum of 255, as QEMU writes: "P6\n<width> <height>\n255\n" then RGB triples.
    public static Screen FromPpm(byte[] file)
    {
        var at = 0;
        string Token()
        {
            while (at < file.Length && char.IsWhiteSpace((char)file[at]))
                at++;
            var start = at;
            while (at < file.Length && !char.IsWhiteSpace((char)file[at]))
                at++;
            return Encoding.ASCII.GetString(file, start, at - start);
        }

        if (Token() != "P6")
            throw new FormatException("the screendump is not a binary PPM");
        var width = int.Parse(Token());
        var height = int.Parse(Token());
        if (Token() != "255")
            throw new FormatException("the screendump's maximum is not 255");
        at++;                                                                   // the one whitespace byte before the pixels
        if (file.Length - at < 3 * width * height)
            throw new FormatException("the screendump is shorter than its size says");
        return new Screen(width, height, file, at);
    }
}
