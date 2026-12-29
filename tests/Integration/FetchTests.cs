using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DotKernel.Tests.Analyzers.Tls;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The shell's fetch and trust (#93) on the image that people start: files over HTTP and HTTPS from servers on the host, whose authority the owner adds. What was
/// fetched is on the disk byte for byte.
/// </summary>
public sealed class FetchTests
{
    private const string Host = "10.0.2.2";                 // this machine, as QEMU's network has it
    private const string Prompt = "(dk> )?";
    private const int Bytes = 300_001;

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task FilesComeOverHttpAndHttps(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-fetch-{Guid.NewGuid():N}")).FullName;
        var now = DateTimeOffset.UtcNow;
        using var root = new TestAuthority.Request("CN=Test Root") { Key = ECDsa.Create(ECCurve.NamedCurves.nistP384), IsAuthority = true, From = now.AddDays(-1), Until = now.AddDays(30) }.Sign(null);
        using var middle = new TestAuthority.Request("CN=Test Middle") { Key = RSA.Create(2048), IsAuthority = true, From = now.AddDays(-1), Until = now.AddDays(30) }.Sign(root);
        using var right = new TestAuthority.Request("CN=x") { Addresses = [Host], From = now.AddDays(-1), Until = now.AddDays(30) }.Sign(middle);
        using var wrong = new TestAuthority.Request("CN=x") { Names = ["www.example.org"], From = now.AddDays(-1), Until = now.AddDays(30) }.Sign(middle);
        await using var secure = new WebServer(right, middle);
        await using var another = new WebServer(wrong, middle);
        await using var plain = new WebServer(null, null);
        var data = FatImage.Pattern(Bytes);
        plain.Files["/root.pem"] = Encoding.ASCII.GetBytes(root.Certificate.ExportCertificatePem());
        plain.Files["/moved"] = Encoding.ASCII.GetBytes($"-> https://{Host}:{secure.Port}/words.txt");
        secure.Files["/file.bin"] = data;
        secure.Files["/words.txt"] = "the first line\nand \u001B[2Jthe last"u8.ToArray();
        secure.Files["/down"] = Encoding.ASCII.GetBytes($"-> http://{Host}:{plain.Port}/root.pem");
        another.Files["/words.txt"] = secure.Files["/words.txt"];
        try
        {
            var system = Path.Combine(directory, "disk.img");
            File.Copy(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "disk.img")), system);
            await using var qemu = Qemu.StartTestImage(arch, image: system, interactive: true, qemuArguments:
                [.. CapabilityTests.FourCpus, "-netdev", "user,id=net0", "-device", "virtio-net-pci-non-transitional,netdev=net0"]);
            var shell = new TypedShell(qemu, arch);
            await shell.SeeAsync("user init: the system is up");
            await shell.SeeAsync("user filesystem: \\S+ is mounted at /, fat32 'DOTKERNEL'");
            await shell.AskAsync("net", ".*10\\.0\\.2\\.15.*");

            // Over HTTP, and then the authority that it brought is added: until that nobody knows it.
            await shell.AskAsync($"fetch http://{Host}:{plain.Port}/root.pem /Home", Prompt + "(saved /Home/root.pem|/Home/root.pem is there already)", 60);
            await shell.AskAsync($"fetch https://{Host}:{secure.Port}/words.txt", Prompt + $"fetch: {Host} has a certificate of an authority that is not trusted", 60);
            await shell.AskAsync("trust add /Home/root.pem", Prompt + "(apps believe Test Root from now on|.* it is there already)");
            await shell.AskAsync("trust list", Prompt + "[0-9a-f]{16}  Test Root \\(added\\)");

            await shell.AskAsync($"fetch https://{Host}:{secure.Port}/words.txt", Prompt + "and \\?\\[2Jthe last", 60);
            await shell.AskAsync($"fetch https://{Host}:{secure.Port}/file.bin /Home/file.bin", Prompt + "(saved /Home/file.bin|/Home/file.bin is there already)", 60);
            await shell.AskAsync($"fetch http://{Host}:{plain.Port}/moved", Prompt + "and \\?\\[2Jthe last", 60);
            await shell.AskAsync($"fetch https://{Host}:{secure.Port}/down", Prompt + $"fetch: {Host} sends on to an address that is not followed", 60);
            await shell.AskAsync($"fetch https://{Host}:{secure.Port}/nothing", Prompt + $"fetch: {Host} answered with status 404", 60);
            await shell.AskAsync($"fetch https://{Host}:{another.Port}/words.txt", Prompt + $"fetch: {Host} has a certificate for another name", 60);
            await shell.AskAsync($"fetch https://{Host}:{plain.Port}/words.txt", Prompt + $"fetch: {Host} .*", 60);
            await shell.AskAsync("shutdown", "user power: turning the machine off: asked for at the shell");
            var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
            Assert.False(result.TimedOut, $"{arch}: the machine did not turn off.\n{result.Transcript}");

            var volume = Path.Combine(directory, "system.fat");
            await SystemDisk.ExtractAsync(system, SystemDisk.FirstSector, SystemDisk.Sectors, volume, cancellation);
            await FatImage.RunAsync(directory, cancellation, "mcopy", "-s", "-n", "-i", volume, "::/Home", directory);
            Assert.Equal(data, await File.ReadAllBytesAsync(Path.Combine(directory, "Home", "file.bin"), cancellation));
            Assert.Equal(plain.Files["/root.pem"], await File.ReadAllBytesAsync(Path.Combine(directory, "Home", "root.pem"), cancellation));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Serves files, over TLS 1.3 when it has a certificate. A file that begins with an arrow sends one on.</summary>
    private sealed class WebServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly SslStreamCertificateContext? _certificate;
        private readonly CancellationTokenSource _end = new();
        private readonly Task _serving;

        public WebServer(TestAuthority? certificate, TestAuthority? authority)
        {
            if (certificate != null)
                _certificate = SslStreamCertificateContext.Create(certificate.Certificate.CopyWithPrivateKey((ECDsa)certificate.Key), new X509Certificate2Collection(authority!.Certificate), offline: true);
            _listener.Start();
            _serving = ServeAsync();
        }

        public Dictionary<string, byte[]> Files { get; } = [];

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
                foreach (var piece in file.Chunk(50_000))
                    await stream.WriteAsync((byte[])[.. Encoding.ASCII.GetBytes($"{piece.Length:x}\r\n"), .. piece, 13, 10], limit.Token);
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
}
