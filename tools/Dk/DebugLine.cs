using System.Globalization;
using System.Text;

namespace DotOS.Tools.Dk;

/// <summary>
/// What <c>dk debug</c> says to the Debug subsystem (#197), in GDB's remote protocol: one question, one answer. What comes back is the machine's word and
/// is checked before use. A null answer: none came in time, or the line was closed.
/// </summary>
public sealed class DebugLine(Stream machine, TimeSpan patience)
{
    private const int MaxAnswer = 64 * 1024;
    private readonly byte[] _buffer = new byte[4096];
    private int _filled;
    private int _at;

    public async Task<string?> AskAsync(string packet, CancellationToken cancellation)
    {
        var sum = (byte)packet.Sum(c => c);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(patience);
        try
        {
            await machine.WriteAsync(Encoding.ASCII.GetBytes($"${packet}#{sum:x2}"), limit.Token);
            return await PacketAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>What GDB's <c>monitor</c> would print.</summary>
    public async Task<string?> MonitorAsync(string command, CancellationToken cancellation)
    {
        var text = new StringBuilder();
        var answer = await AskAsync("qRcmd," + Convert.ToHexStringLower(Encoding.ASCII.GetBytes(command)), cancellation);
        while (answer != null && answer.StartsWith('O') && answer != "OK" && text.Length < MaxAnswer)
        {
            if (!TryBytes(answer[1..], out var bytes))
                return null;
            text.Append(Encoding.ASCII.GetString(bytes));
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            limit.CancelAfter(patience);
            try
            {
                answer = await PacketAsync(limit.Token);
            }
            catch (Exception e) when (e is IOException || (e is OperationCanceledException && !cancellation.IsCancellationRequested))
            {
                return null;
            }
        }

        return answer == "OK" ? text.ToString() : null;
    }

    /// <summary>Null when not all of it can be read.</summary>
    public async Task<byte[]?> ReadAsync(ulong address, int length, CancellationToken cancellation)
    {
        var answer = await AskAsync(string.Create(CultureInfo.InvariantCulture, $"m{address:x},{length:x}"), cancellation);
        return answer != null && TryBytes(answer, out var bytes) && bytes.Length == length ? bytes : null;
    }

    internal static bool TryBytes(string hex, out byte[] bytes)
    {
        bytes = [];
        if (hex.Length % 2 != 0 || !hex.All(char.IsAsciiHexDigit))
            return false;
        bytes = Convert.FromHexString(hex);
        return true;
    }

    // The next one whose sum is right, acknowledged. Acknowledgements and anything between packets are passed over.
    private async Task<string?> PacketAsync(CancellationToken cancellation)
    {
        while (true)
        {
            int next;
            while ((next = await ByteAsync(cancellation)) != '$')
            {
                if (next < 0)
                    return null;
            }

            var text = new StringBuilder();
            while ((next = await ByteAsync(cancellation)) != '#')
            {
                if (next < 0 || text.Length == MaxAnswer)
                    return null;
                text.Append((char)next);
            }

            var high = await ByteAsync(cancellation);
            var low = await ByteAsync(cancellation);
            if (high < 0 || low < 0)
                return null;
            var packet = text.ToString();
            var isRight = byte.TryParse($"{(char)high}{(char)low}", NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var sum) && sum == (byte)packet.Sum(c => c);
            await machine.WriteAsync(isRight ? "+"u8.ToArray() : "-"u8.ToArray(), cancellation);
            if (isRight)
                return packet;
        }
    }

    private async Task<int> ByteAsync(CancellationToken cancellation)
    {
        if (_at == _filled)
        {
            _filled = await machine.ReadAsync(_buffer, cancellation);
            _at = 0;
            if (_filled == 0)
                return -1;
        }

        return _buffer[_at++];
    }
}
