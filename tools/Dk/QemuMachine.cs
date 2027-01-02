using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

namespace DotOS.Tools.Dk;

/// <summary>A machine under build/run.sh for <see cref="SystemTests"/>, which ends with this.</summary>
public sealed class QemuMachine : ITestMachine, IDisposable
{
    private readonly Process _process;
    private readonly int _port;
    private readonly Channel<string> _output = Channel.CreateUnbounded<string>();

    /// <param name="start">What to start: it may not have a terminal, as the machine's console is its input and output.</param>
    /// <param name="port">That of its line for packages, on this computer.</param>
    public QemuMachine(ProcessStartInfo start, int port)
    {
        (start.UseShellExecute, start.RedirectStandardInput, start.RedirectStandardOutput, start.RedirectStandardError) = (false, true, true, true);
        (start.StandardOutputEncoding, start.StandardErrorEncoding) = (Encoding.Latin1, Encoding.Latin1);
        _process = Process.Start(start) ?? throw new InvalidOperationException("could not start " + start.FileName);
        _port = port;
        _ = PumpAsync();
    }

    public async Task<string?> ReadAsync(TimeSpan patience)
    {
        using var limit = new CancellationTokenSource(patience);
        try
        {
            if (!await _output.Reader.WaitToReadAsync(limit.Token))
                return null;
        }
        catch (OperationCanceledException)
        {
            return "";
        }

        var text = new StringBuilder();
        while (_output.Reader.TryRead(out var piece))
            text.Append(piece);
        return text.ToString();
    }

    public async Task TypeAsync(string text)
    {
        try
        {
            await _process.StandardInput.WriteAsync(text);
            await _process.StandardInput.FlushAsync();
        }
        catch (IOException)
        {
            // It has just ended, which reading tells.
        }
    }

    public async Task<(string? Name, string Problem)> InstallAsync(string package, CancellationToken cancellation)
    {
        var last = "";
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(System.Net.IPAddress.Loopback, _port, cancellation);
            await using var line = client.GetStream();
            var isInstalled = await Deployer.DeployAsync(line, await File.ReadAllBytesAsync(package, cancellation), said => last = said, cancellation);
            return isInstalled && last.Split(' ') is ["installed", var name, ..] ? (name, "") : (null, last);
        }
        catch (Exception e) when (e is IOException or SocketException or TimeoutException or OperationCanceledException)
        {
            return (null, e.Message);
        }
    }

    public void Dispose()
    {
        try
        {
            // The script's child is the machine.
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit();
        }
        catch (InvalidOperationException)
        {
            // It had ended.
        }

        _process.Dispose();
    }

    private async Task PumpAsync()
    {
        await Task.WhenAll(PumpAsync(_process.StandardOutput), PumpAsync(_process.StandardError));
        _output.Writer.Complete();
    }

    private async Task PumpAsync(StreamReader from)
    {
        var buffer = new char[4096];
        try
        {
            while (await from.ReadAsync(buffer) is var read and > 0)
                await _output.Writer.WriteAsync(new string(buffer, 0, read));
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // The machine is being ended.
        }
    }
}
