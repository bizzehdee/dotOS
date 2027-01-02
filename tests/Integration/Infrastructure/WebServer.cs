using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DotOS.Tests.Analyzers.Tls;

namespace DotOS.Tests.Integration.Infrastructure;

/// <summary>Serves files, over TLS 1.3 when it has a certificate. A file that begins with an arrow sends one on.</summary>
internal sealed class WebServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly SslStreamCertificateContext? _certificate;
    private readonly CancellationTokenSource _end = new();
    private readonly Task _serving;
    private Func<Task>? _halfway;

    public WebServer(TestAuthority? certificate, TestAuthority? authority)
    {
        if (certificate != null)
            _certificate = SslStreamCertificateContext.Create(certificate.Certificate.CopyWithPrivateKey((ECDsa)certificate.Key), new X509Certificate2Collection(authority!.Certificate), offline: true);
        _listener.Start();
        _serving = ServeAsync();
    }

    public ConcurrentDictionary<string, byte[]> Files { get; } = [];

    /// <summary>What happens when a file is half sent; the rest follows after it.</summary>
    public Func<Task>? Halfway { set => _halfway = value; }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public async ValueTask DisposeAsync()
    {
        await _end.CancelAsync();
        _listener.Stop();
        await _serving;
        _end.Dispose();
    }

    private async Task ServeAsync()
    {
        while (!_end.IsCancellationRequested)
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(_end.Token);
                await AnswerAsync(client.GetStream());
            }
            catch (Exception problem) when (problem is IOException or AuthenticationException or OperationCanceledException or SocketException)
            {
                // A client that does not believe it goes away.
            }
        }
    }

    private async Task AnswerAsync(Stream stream)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_end.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        SslStream? secure = null;
        if (_certificate != null)
        {
            stream = secure = new SslStream(stream);
            await secure.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificateContext = _certificate, EnabledSslProtocols = SslProtocols.Tls13 }, limit.Token);
        }

        var request = new StringBuilder();
        var one = new byte[1];
        while (!request.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await stream.ReadAsync(one, limit.Token) == 0)
                return;
            request.Append((char)one[0]);
        }

        var words = request.ToString().Split(' ');
        var file = words is ["GET", var path, ..] && Files.TryGetValue(path, out var found) ? found : null;
        var isMove = file != null && file.AsSpan().StartsWith("-> "u8);
        var head = file == null ? "404 Not Found\r\nContent-Length: 0" : isMove ? $"302 Found\r\nContent-Length: 0\r\nLocation: {Encoding.ASCII.GetString(file[3..])}" : "200 OK\r\nTransfer-Encoding: chunked";
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {head}\r\nConnection: close\r\n\r\n"), limit.Token);
        if (file != null && !isMove)
        {
            foreach (var (index, piece) in file.Chunk(50_000).Index())
            {
                if (index * 100_000L >= file.Length && Interlocked.Exchange(ref _halfway, null) is { } halfway)
                    await halfway().WaitAsync(limit.Token);      // a test that failed never lets it go on
                await stream.WriteAsync((byte[])[.. Encoding.ASCII.GetBytes($"{piece.Length:x}\r\n"), .. piece, 13, 10], limit.Token);
            }

            await stream.WriteAsync("0\r\n\r\n"u8.ToArray(), limit.Token);
        }

        if (secure != null)
            await secure.ShutdownAsync();
        // Until the client has it all.
        while (await stream.ReadAsync(new byte[256], limit.Token) != 0)
        {
        }
    }
}
