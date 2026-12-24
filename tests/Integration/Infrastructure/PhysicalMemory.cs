using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace DotKernel.Tests.Integration.Infrastructure;

/// <summary>
/// The machine's physical memory and device registers through QEMU's GDB server (#72), behind the system's back. The machine stands
/// still from <see cref="ConnectAsync"/> until this is disposed of.
/// </summary>
public sealed class PhysicalMemory : IAsyncDisposable
{
    private readonly Socket _socket;

    private PhysicalMemory(Socket socket) => _socket = socket;

    /// <summary>QEMU's arguments for a GDB server on <paramref name="socketPath"/>, with the machine running until somebody connects.</summary>
    public static string[] Arguments(string socketPath) => ["-gdb", $"unix:{socketPath},server=on,wait=off"];

    public static async Task<PhysicalMemory> ConnectAsync(string socketPath, CancellationToken cancellationToken)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken);
        var memory = new PhysicalMemory(socket);
        await memory.CommandAsync("Qqemu.PhyMemMode:1", cancellationToken);
        return memory;
    }

    public async Task<byte[]> ReadAsync(ulong address, int bytes, CancellationToken cancellationToken) =>
        Convert.FromHexString(await CommandAsync(string.Create(CultureInfo.InvariantCulture, $"m{address:x},{bytes:x}"), cancellationToken));

    /// <summary>In one access, as long as <paramref name="data"/> is no longer than a register.</summary>
    public Task WriteAsync(ulong address, byte[] data, CancellationToken cancellationToken) =>
        CommandAsync(string.Create(CultureInfo.InvariantCulture, $"M{address:x},{data.Length:x}:{Convert.ToHexStringLower(data)}"), cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await CommandAsync("D", CancellationToken.None);
        _socket.Dispose();
    }

    // $<text>#<checksum>, answered in the same form behind a "+".
    private async Task<string> CommandAsync(string text, CancellationToken cancellationToken)
    {
        var checksum = Encoding.ASCII.GetBytes(text).Aggregate(0, (sum, b) => sum + b & 0xFF);
        await _socket.SendAsync(Encoding.ASCII.GetBytes($"${text}#{checksum:x2}"), cancellationToken);
        var received = new StringBuilder();
        var buffer = new byte[4096];
        while (true)
        {
            var count = await _socket.ReceiveAsync(buffer, cancellationToken);
            if (count == 0)
                throw new EndOfStreamException("QEMU closed its GDB socket");
            received.Append(Encoding.ASCII.GetString(buffer, 0, count));
            var answer = received.ToString();
            var start = answer.IndexOf('$', StringComparison.Ordinal);
            var end = answer.IndexOf('#', StringComparison.Ordinal);
            if (start < 0 || end < start || answer.Length < end + 3)
                continue;
            await _socket.SendAsync("+"u8.ToArray(), cancellationToken);
            answer = answer[(start + 1)..end];
            return answer.StartsWith('E') || answer.Length == 0 ? throw new InvalidOperationException($"GDB command {text} failed: '{answer}'") : answer;
        }
    }
}
