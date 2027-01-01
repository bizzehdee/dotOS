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

    /// <summary>#253, with a server that reads little at a time.</summary>
    [Theory]
    [InlineData("www.example.org")]
    [InlineData("192.0.2.1")]
    public async Task AConnectionCanBeAwaitedAndBothWaysGoTogether(string host)
    {
        Assert.True(_api.TrustAuthority(_root.Encoded));
        var (there, back) = (Pattern(150_000, 3), Pattern(200_000, 4));
        var server = Serve(async stream =>
        {
            var writing = Task.Run(() => stream.WriteAsync(back).AsTask());
            var received = new byte[there.Length];
            await stream.ReadExactlyAsync(received);
            Assert.Equal(there, received);
            await writing;
            await stream.ShutdownAsync();
        });
        _network.Room = 100;
        using var done = new CancellationTokenSource();
        var reading = Task.Run(async () =>
        {
            while (!done.IsCancellationRequested)
            {
                await Task.Delay(1);
                _network.MakeRoom(3000);
            }
        }, Token);
        Assert.Equal(Status.Ok, NativeApi.Network(out var network));
        var (status, stream, failure) = await network.ConnectSecurelyAsync(host, 443, 20 * Second, Token, "http/1.1");
        Assert.Equal((Status.Ok, TlsProblem.None, "http/1.1"), (status, failure.Problem, stream.Protocol));
        var sending = stream.SendAsync(there, 20 * Second, Token);
        Assert.Equal(back, await ReceiveAllAsync(stream));
        Assert.Equal((Status.Ok, there.Length), await sending);
        Assert.Equal(Status.Ok, await stream.FinishAsync(20 * Second, Token));
        await server;
        stream.Close();
        stream.Close();
        Assert.Equal(1, _network.Closed);
        done.Cancel();
        await reading;
    }

    /// <summary>The server reads nothing before all that it sends was read: whoever receives must not wait for the one who sends.</summary>
    [Fact]
    public async Task ReceivingDoesNotWaitForRoomToSend()
    {
        var (server, stream) = await OpenAsync(async stream => await stream.WriteAsync(Pattern(100_000, 1)));
        _network.Room = 0;
        var sending = stream.SendAsync(new byte[70_000], 0, Token);
        var into = new byte[100_000];
        for (var at = 0; at < into.Length;)
        {
            var (status, received) = await stream.ReceiveAsync(into, at, into.Length - at, 20 * Second, Token);
            Assert.Equal(Status.Ok, status);
            at += received;
        }

        Assert.Equal(Pattern(100_000, 1), into);
        Assert.False(sending.IsCompleted);
        _network.MakeRoom(int.MaxValue);
        Assert.Equal((Status.Ok, 70_000), await sending.WaitAsync(s_patience, Token));
        await server;
        stream.Close();
    }

    [Fact]
    public async Task CancellingLosesNothingOfWhatIsReceivedAndSendsNothingTwice()
    {
        var all = Pattern(40_000, 7);
        var goOn = new TaskCompletionSource();
        var (server, stream) = await OpenAsync(async stream =>
        {
            await goOn.Task;
            await stream.WriteAsync("here"u8.ToArray());
            var received = new byte[all.Length];
            await stream.ReadExactlyAsync(received);
            Assert.Equal(all, received);
        });
        var into = new byte[10];
        using (var soon = new CancellationTokenSource(20))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream.ReceiveAsync(into, 0, soon.Token).WaitAsync(s_patience, Token));
        Assert.Equal((Status.TimedOut, 0), await stream.ReceiveAsync(into, Second / 50, Token));
        goOn.SetResult();
        Assert.Equal((Status.Ok, 4), await stream.ReceiveAsync(into, 20 * Second, Token));

        // It was encrypted as a whole, and part of it has gone: the rest goes first with what comes next.
        _network.Room = 5000;
        using (var soon = new CancellationTokenSource(20))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream.SendAsync(all[..30_000], 0, soon.Token).WaitAsync(s_patience, Token));
        _network.Room = 5000;
        Assert.Equal((Status.TimedOut, 0), await stream.SendAsync(all[30_000..], Second / 50, Token));
        _network.Room = int.MaxValue;
        Assert.Equal((Status.Ok, 10_000), await stream.SendAsync(all, 30_000, 10_000, 20 * Second, Token));
        await server;
        stream.Close();
    }

    [Theory]
    [MemberData(nameof(Rounds))]
    public async Task ClosingEndsWhatIsAwaited(int round)
    {
        var (server, stream) = await OpenAsync(async stream => await stream.WriteAsync(new byte[round * 1000]));
        var into = new byte[50_000];
        var receiving = Task.Run(async () =>
        {
            Status status;
            while ((status = (await stream.ReceiveAsync(into, 0, Token)).Status) == Status.Ok)
            {
            }

            return status;
        }, Token);
        _network.Room = round % 2 == 0 ? 0 : int.MaxValue;
        var sending = stream.SendAsync(new byte[1000], 0, Token);
        stream.Close();
        Assert.Equal(Status.InvalidHandle, await receiving.WaitAsync(s_patience, Token));
        Assert.Contains((await sending.WaitAsync(s_patience, Token)).Status, new[] { Status.InvalidHandle, Status.Ok });
        Assert.Equal(Status.InvalidHandle, (await stream.SendAsync([1], 0, Token)).Status);
        Assert.Equal(1, _network.Closed);
        await server;
    }

    public static TheoryData<int> Rounds => [.. Enumerable.Range(0, 12)];

    [Fact]
    public async Task WhatIsAwaitedFailsAsWhatWaitsDoes()
    {
        Assert.Equal(Status.Ok, NativeApi.Network(out var network));
        var server = Serve(_ => Task.CompletedTask);
        var (status, stream, failure) = await network.ConnectSecurelyAsync("www.example.org", 443, 20 * Second, Token);
        Assert.Equal((Status.MissingRights, null, TlsProblem.Certificate, CertificateProblem.NotTrusted), (status, stream, failure.Problem, failure.Certificate));
        Assert.Equal(1, _network.Closed);
        await Assert.ThrowsAnyAsync<Exception>(() => server);

        // A server that says nothing.
        _network.OnSent = null;
        (status, _, failure) = await network.ConnectSecurelyAsync("www.example.org", 443, Second / 20, Token);
        Assert.Equal((Status.TimedOut, TlsProblem.None, 2), (status, failure.Problem, _network.Closed));
        using var soon = new CancellationTokenSource(20);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => network.ConnectSecurelyAsync("www.example.org", 443, 0, soon.Token));
        Assert.Equal(3, _network.Closed);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => network.ConnectSecurelyAsync("www.example.org", 443, 0, soon.Token));
        Assert.Equal(3, _network.Closed);
        Assert.Equal(Status.InvalidArgument, (await network.ConnectSecurelyAsync("a b", 443, Second, Token)).Status);
        _network.Refusing = "192.0.2.1";
        Assert.Equal(Status.PeerDied, (await network.ConnectSecurelyAsync("www.example.org", 443, Second, Token)).Status);
    }

    /// <summary>Checking a certificate takes time, which the thread of an app's GUI does not have.</summary>
    [Fact]
    public async Task TheCertificateIsNotCheckedOnTheThreadThatCalls()
    {
        var own = new RootList();
        Assert.True(own.Add(_root.Encoded));
        var roots = new WatchedRoots(own);
        // The server has answered before anybody looks, so that no wait brings another thread in.
        _network.OnSent = sent =>
        {
            _end.Take(sent);
            Thread.Sleep(300);
        };
        var server = Serve(_ => Task.CompletedTask);
        Assert.Equal(Status.Ok, NativeApi.Network(out var network));
        Task<(Status Status, TlsStream Stream, TlsFailure Failure)>? connecting = null;
        var caller = new Thread(() => connecting = network.ConnectSecurelyAsync("www.example.org", 443, roots, 20 * Second, Token)) { IsBackground = true };
        caller.Start();
        Assert.True(caller.Join(s_patience));
        var (status, stream, _) = await connecting!;
        Assert.Equal(Status.Ok, status);
        Assert.NotEmpty(roots.Threads);
        Assert.All(roots.Threads, thread => Assert.True(thread.IsThreadPoolThread && thread.Id != caller.ManagedThreadId));
        await server;
        stream.Close();
    }

    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(20);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static byte[] Pattern(int bytes, int seed)
    {
        var data = new byte[bytes];
        new Random(seed).NextBytes(data);
        return data;
    }

    private async Task<(Task Server, TlsStream Stream)> OpenAsync(Func<SslStream, Task> talk)
    {
        _api.TrustAuthority(_root.Encoded);
        var server = Serve(talk);
        Assert.Equal(Status.Ok, NativeApi.Network(out var network));
        var (status, stream, _) = await network.ConnectSecurelyAsync("www.example.org", 443, 20 * Second, Token);
        Assert.Equal(Status.Ok, status);
        return (server, stream);
    }

    private static async Task<byte[]> ReceiveAllAsync(TlsStream stream)
    {
        var all = new List<byte>();
        var part = new byte[10_000];
        while (true)
        {
            var (status, received) = await stream.ReceiveAsync(part, 20 * Second, Token);
            Assert.Equal(Status.Ok, status);
            if (received == 0)
                return [.. all];
            all.AddRange(part[..received]);
        }
    }

    private sealed class WatchedRoots(ITrustedRoots inner) : ITrustedRoots
    {
        public List<(int Id, bool IsThreadPoolThread)> Threads { get; } = [];

        public TrustedRoot? Find(byte[] subject, int index)
        {
            Threads.Add((Environment.CurrentManagedThreadId, Thread.CurrentThread.IsThreadPoolThread));
            return inner.Find(subject, index);
        }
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
