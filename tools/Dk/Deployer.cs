using System.Text;

namespace DotKernel.Tools.Dk;

/// <summary>
/// The host's side of <c>dk deploy</c> (#78, docs/toolchain.md, "Deploying to a running machine"), over a stream to the machine's first virtio
/// console; the Deploy subsystem's DeployReceiver is the other.
/// </summary>
public static class Deployer
{
    private const int MaxLine = 1024;
    private const int PartBytes = 16 * 1024;

    // The owner has two minutes to answer, and a package may take a while to be stored.
    private static readonly TimeSpan AnswerLimit = TimeSpan.FromSeconds(150);

    /// <summary>Sends <paramref name="package"/>, telling <paramref name="say"/> what happens; whether the machine installed it.</summary>
    public static async Task<bool> DeployAsync(Stream machine, ReadOnlyMemory<byte> package, Action<string> say, CancellationToken cancellation)
    {
        var request = Encoding.ASCII.GetBytes($"\nDKDEPLOY 1 {package.Length}\n");
        await machine.WriteAsync(request, cancellation);
        var isSent = false;
        while (true)
        {
            var answer = await ReadLineAsync(machine, cancellation);
            var (word, rest) = answer.IndexOf(' ', StringComparison.Ordinal) is var space and > 0 ? (answer[..space], answer[(space + 1)..]) : (answer, "");
            switch (word)
            {
                case "wait":
                    say("waiting " + rest);
                    break;
                case "send" when !isSent:
                    isSent = true;
                    for (var at = 0; at < package.Length; at += PartBytes)
                        await machine.WriteAsync(package.Slice(at, Math.Min(PartBytes, package.Length - at)), cancellation);
                    await machine.FlushAsync(cancellation);
                    break;
                case "late" when !isSent:
                    // An earlier deployment was broken off, and swallowed the request.
                    await machine.WriteAsync(request, cancellation);
                    break;
                case "done":
                    say("installed " + rest);
                    return true;
                case "no":
                    say("not installed: " + rest);
                    return false;
                default:
                    say("the machine gave up: " + Printable(answer));
                    return false;
            }
        }
    }

    private static async Task<string> ReadLineAsync(Stream machine, CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(AnswerLimit);
        var line = new StringBuilder();
        var one = new byte[1];
        while (true)
        {
            int read;
            try
            {
                read = await machine.ReadAsync(one, limit.Token);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                throw new TimeoutException("the machine does not answer");
            }

            if (read == 0)
                throw new EndOfStreamException("the machine has gone");
            if (one[0] == '\n')
                return Printable(line.ToString());
            if (line.Length < MaxLine)
                line.Append((char)one[0]);
        }
    }

    // It goes to a terminal, and the machine is not trusted with that.
    private static string Printable(string text) => string.Concat(text.Select(c => c is >= ' ' and < '\x7F' ? c : '?'));
}
