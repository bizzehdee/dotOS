using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DotOS.Tests.Integration.Infrastructure;

/// <summary>
/// The editor's side of the Debug Adapter Protocol, over an adapter's standard input and output as VS Code has it: messages with a <c>Content-Length</c>, requests that
/// are answered by number, and events in between.
/// </summary>
internal sealed class DapClient : IAsyncDisposable
{
    private const string LengthHeader = "Content-Length:";
    private static readonly TimeSpan EndTimeout = TimeSpan.FromSeconds(15);

    private readonly Process _process;
    private readonly List<JsonNode> _unread = [];
    private readonly StringBuilder _transcript = new();
    private int _sequence;

    private DapClient(Process process) => _process = process;

    public string Transcript
    {
        get
        {
            lock (_transcript)
                return _transcript.ToString();
        }
    }

    public int ProcessId => _process.Id;

    public static DapClient Start(string fileName, IEnumerable<string> arguments, string workingDirectory)
    {
        var process = new Process
        {
            StartInfo = new ProcessStartInfo(fileName, arguments)
            {
                WorkingDirectory = workingDirectory, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            },
        };
        var client = new DapClient(process);
        process.ErrorDataReceived += (_, e) => client.Note("stderr: " + e.Data);
        process.Start();
        process.BeginErrorReadLine();
        return client;
    }

    /// <summary>Sends a request without waiting for its answer, whose number it returns.</summary>
    public async Task<int> SendAsync(string command, JsonObject? arguments, CancellationToken cancellationToken)
    {
        var message = new JsonObject { ["seq"] = ++_sequence, ["type"] = "request", ["command"] = command };
        if (arguments != null)
            message["arguments"] = arguments;
        var body = Encoding.UTF8.GetBytes(message.ToJsonString());
        Note("-> " + message.ToJsonString());
        var stream = _process.StandardInput.BaseStream;
        await stream.WriteAsync(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{LengthHeader} {body.Length}\r\n\r\n")), cancellationToken);
        await stream.WriteAsync(body, cancellationToken);
        await stream.FlushAsync(cancellationToken);
        return _sequence;
    }

    /// <summary>The body of the answer to request <paramref name="number"/>; an exception when it failed.</summary>
    public async Task<JsonNode?> AnswerAsync(int number, CancellationToken cancellationToken)
    {
        var answer = await NextAsync(message => (string?)message["type"] == "response" && (int?)message["request_seq"] == number, cancellationToken);
        return (bool?)answer["success"] == true ? answer["body"] : throw new InvalidOperationException($"The adapter refused: {answer.ToJsonString()}\n{Transcript}");
    }

    public async Task<JsonNode?> RequestAsync(string command, JsonObject? arguments, CancellationToken cancellationToken) =>
        await AnswerAsync(await SendAsync(command, arguments, cancellationToken), cancellationToken);

    /// <summary>The body of the next event called <paramref name="name"/>, or of one that came and was not asked for yet.</summary>
    public async Task<JsonNode?> EventAsync(string name, CancellationToken cancellationToken) =>
        (await NextAsync(message => (string?)message["type"] == "event" && (string?)message["event"] == name, cancellationToken))["body"];

    /// <summary>As an editor that crashed: nobody is at the other end any more.</summary>
    public void HangUp() => _process.StandardInput.Close();

    /// <summary>Whether the adapter ends by itself within a few seconds.</summary>
    public async Task<bool> EndsAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(EndTimeout);
        try
        {
            await _process.WaitForExitAsync(timeout.Token);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    public ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
            _process.Kill(entireProcessTree: true);
        _process.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task<JsonNode> NextAsync(Predicate<JsonNode> isIt, CancellationToken cancellationToken)
    {
        while (true)
        {
            var index = _unread.FindIndex(isIt);
            if (index >= 0)
            {
                var found = _unread[index];
                _unread.RemoveAt(index);
                return found;
            }

            _unread.Add(await ReadAsync(cancellationToken));
        }
    }

    private async Task<JsonNode> ReadAsync(CancellationToken cancellationToken)
    {
        var stream = _process.StandardOutput.BaseStream;
        var length = 0;
        while (true)
        {
            var line = await ReadHeaderAsync(stream, cancellationToken);
            if (line.Length == 0)
                break;
            // Anything else would break an editor too.
            if (!line.StartsWith(LengthHeader, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"The adapter wrote '{line}' where a header belongs.\n{Transcript}");
            length = int.Parse(line.AsSpan(LengthHeader.Length), CultureInfo.InvariantCulture);
        }

        var body = new byte[length];
        await stream.ReadExactlyAsync(body, cancellationToken);
        var message = JsonNode.Parse(body) ?? throw new JsonException("The adapter sent nothing in a message.");
        Note("<- " + message.ToJsonString());
        return message;
    }

    private async Task<string> ReadHeaderAsync(Stream stream, CancellationToken cancellationToken)
    {
        var line = new StringBuilder();
        var one = new byte[1];
        while (true)
        {
            if (await stream.ReadAsync(one, cancellationToken) == 0)
                throw new EndOfStreamException($"The adapter ended.\n{Transcript}");
            if (one[0] == '\n')
                return line.ToString().TrimEnd('\r');
            line.Append((char)one[0]);
        }
    }

    private void Note(string line)
    {
        lock (_transcript)
            _transcript.AppendLine(line);
    }
}
