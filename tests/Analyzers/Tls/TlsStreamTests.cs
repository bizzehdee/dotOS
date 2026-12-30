using System.Collections.Concurrent;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DotOS.Abi;
using DotOS.Api;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Sdk.Testing;
using DotOS.Tls;
using DotOS.User.Runtime;
using DotOS.Tests.Analyzers.Block;
using Xunit;

namespace DotOS.Tests.Analyzers.Tls;

/// <summary>What an app has of TLS (#93): <see cref="NetworkAccess.ConnectSecurely(string, ushort, ulong, out TlsStream, out TlsFailure, string[])"/> over a socket in memory, with .NET's server at its end.</summary>
[Collection(BlockCollection.Name)]                  // its sockets have buffers, which others count
public sealed class TlsStreamTests : IDisposable
{
    private const ulong Second = 1_000_000_000;

    private readonly TestAuthority _root = TestAuthority.Root();
    private readonly TestAuthority _server;
    private readonly AppNetworkTests.PlayedApp _network = new() { Addresses = ["192.0.2.1"] };
    private readonly ServerEnd _end;
    private readonly HostApi _api = HostApi.Start("app");
    private readonly PlayedTime _time = new();

    public TlsStreamTests()
    {
        _server = new TestAuthority.Request("CN=x") { Names = ["www.example.org"], Addresses = ["192.0.2.1"] }.Sign(_root);
        _end = new ServerEnd(_network);
        _network.OnSent = _end.Take;
        _api.GrantNetwork(HostIpc.Serve(new AppNetworkDispatcher(_network)));
        _api.Grant(NativeApi.TimeHandle, HostIpc.Serve(new TimeDispatcher(_time)));
    }

    public void Dispose()
    {
        _end.Dispose();
        _server.Dispose();
        _root.Dispose();
        _api.Dispose();
    }

    [Theory]
    [InlineData("www.example.org")]
    [InlineData("192.0.2.1")]
    public async Task AnAppTalksWithAServerThatItsSystemTrusts(string host)
    {
        Assert.True(_api.TrustAuthority(_root.Encoded));
        var data = new byte[300_000];
        new Random(3).NextBytes(data);
        var server = Serve(async stream =>
        {
            var received = new byte[data.Length];
            await stream.ReadExactlyAsync(received);
            Assert.Equal(data, received);
            await stream.WriteAsync(received);
            await stream.ShutdownAsync();
        });
        Assert.Equal(Status.Ok, NativeApi.Network(out var network));
        Assert.Equal(Status.Ok, network.ConnectSecurely(host, 443, 20 * Second, out var stream, out var failure, "http/1.1"));
        Assert.Equal((TlsProblem.None, "http/1.1"), (failure.Problem, stream.Protocol));
        Assert.Equal((Status.Ok, data.Length), (stream.Send(data, 20 * Second, out var sent), sent));
        var back = new List<byte>();
        var part = new byte[10_000];
        int count;
        while (true)
        {
            Assert.Equal(Status.Ok, stream.Receive(part, 20 * Second, out count));
            if (count == 0)
                break;
            back.AddRange(part[..count]);
        }

        Assert.Equal(data, back);
        await server;
        Assert.Equal(Status.Ok, stream.Finish(Second));
        stream.Close();
        Assert.Equal(1, _network.Closed);
    }

    [Fact]
    public async Task OneThatIsNotTrustedIsRefusedAndTheConnectionClosed()
    {
        foreach (var (trusts, now, expected) in new[]
        {
            (false, TestAuthority.Now, CertificateProblem.NotTrusted), (true, TestAuthority.Now.AddYears(1), CertificateProblem.Expired), (true, DateTimeOffset.UnixEpoch, CertificateProblem.NoClock),
        })
        {
            if (trusts)
                _api.TrustAuthority(_root.Encoded);
            _time.Now = now;
            var closed = _network.Closed;
            var server = Serve(_ => Task.CompletedTask);
            Assert.Equal(Status.Ok, NativeApi.Network(out var network));
            Assert.Equal(Status.MissingRights, network.ConnectSecurely("www.example.org", 443, 20 * Second, out var stream, out var failure));
            Assert.Null(stream);
            Assert.Equal((TlsProblem.Certificate, expected), (failure.Problem, failure.Certificate));
            Assert.NotEmpty(failure.Describe());
            Assert.Equal(closed + 1, _network.Closed);
            await Assert.ThrowsAnyAsync<Exception>(() => server);       // it was told
        }
    }

    [Fact]
    public async Task AnAppCanBringItsOwnAuthority()
    {
        var own = new RootList();
        Assert.True(own.Add(_root.Encoded));
        var server = Serve(stream => stream.WriteAsync("x"u8.ToArray()).AsTask());
        Assert.Equal(Status.Ok, NativeApi.Network(out var network));
        Assert.Equal(Status.Ok, network.ConnectSecurely("www.example.org", 443, own, 20 * Second, out var stream, out _));
        await server;
        var part = new byte[5000];
        Assert.Equal((Status.Ok, 1), (stream.Receive(part, 20 * Second, out var count), count));

        // Nothing comes, and then the connection just ends.
        Assert.Equal(Status.TimedOut, stream.Receive(part, 20_000_000, out _));
        _network.HasFinished = true;
        Assert.Equal((Status.PeerDied, 0), (stream.Receive(part, 20 * Second, out count), count));
        Assert.Equal(TlsProblem.CutShort, stream.Failure.Problem);
        Assert.Equal(Status.PeerDied, stream.Send(part, Second, out _));
        stream.Close();
    }

    [Fact]
    public void AServerThatSaysNothingIsNotWaitedForForEver()
    {
        Assert.Equal(Status.Ok, NativeApi.Network(out var network));
        Assert.Equal(Status.TimedOut, network.ConnectSecurely("www.example.org", 443, 50_000_000, out _, out var failure));
        Assert.Equal(TlsProblem.None, failure.Problem);
        Assert.Equal(1, _network.Closed);
        Assert.Equal(Status.InvalidArgument, network.ConnectSecurely("a b", 443, Second, out _, out _));
    }

    [Fact]
    public void ItNeedsToKnowTheTime()
    {
        using var api = HostApi.Start("without time");
        api.GrantNetwork(HostIpc.Serve(new AppNetworkDispatcher(_network)));
        Assert.Equal(Status.Ok, NativeApi.Network(out var network));
        Assert.Equal(Status.NotFound, network.ConnectSecurely("www.example.org", 443, Second, out _, out _));
        Assert.Empty(_network.Tried);
    }

    private Task Serve(Func<SslStream, Task> talk) => Task.Run(async () =>
    {
        await using var stream = new SslStream(_end, leaveInnerStreamOpen: true);
        await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = _server.Certificate.CopyWithPrivateKey((ECDsa)_server.Key), EnabledSslProtocols = SslProtocols.Tls13, ApplicationProtocols = [SslApplicationProtocol.Http11],
        });
        await talk(stream);
    }, TestContext.Current.CancellationToken);

    private sealed class PlayedTime : ITime
    {
        public DateTimeOffset Now { get; set; } = TestAuthority.Now;

        public Status Monotonic(out ulong nanoseconds) => throw new NotSupportedException();

        public Status UtcNow(out ulong unixNanoseconds)
        {
            unixNanoseconds = (ulong)Now.ToUnixTimeSeconds() * Second;
            return unixNanoseconds == 0 ? Status.WouldBlock : Status.Ok;
        }

        public Status SetUtc(ulong unixNanoseconds) => throw new NotSupportedException();

        public Status SeedUtc(ulong unixNanoseconds) => throw new NotSupportedException();

        public Status Source(out UtcSource source) => throw new NotSupportedException();
    }

    /// <summary>The server's end of the socket.</summary>
    private sealed class ServerEnd(AppNetworkTests.PlayedApp network) : Stream
    {
        private readonly BlockingCollection<byte[]> _sent = [];
        private byte[] _left = [];

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public void Take(byte[] sent) => _sent.Add(sent);

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_left.Length == 0)
                _left = _sent.Take(TestContext.Current.CancellationToken);
            var taken = Math.Min(count, _left.Length);
            _left.AsSpan(0, taken).CopyTo(buffer.AsSpan(offset));
            _left = _left[taken..];
            return taken;
        }

        public override void Write(byte[] buffer, int offset, int count) => network.GiveNow(buffer.AsSpan(offset, count).ToArray());

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
