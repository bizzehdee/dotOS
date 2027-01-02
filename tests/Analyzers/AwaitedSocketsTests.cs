using DotOS.Abi;
using DotOS.Api;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Tests.Analyzers.Block;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>What of DotOS.Api can be awaited (#251), against a network that the test plays.</summary>
[Collection(BlockCollection.Name)]
public sealed class AwaitedSocketsTests
{
    private const ulong Millisecond = 1_000_000;
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task AConnectionIsOpenedByNameOnceItIsThere()
    {
        var (network, played) = AppNetworkTests.Start();
        played.Addresses = ["2001:db8::1", "192.0.2.1", "192.0.2.2"];
        played.Silent = "2001:db8::1";
        played.Refusing = "192.0.2.1";
        played.IsLookingUp = true;
        var connecting = network.ConnectAsync("example.com", 80, 900 * Millisecond, Token);
        await Task.Delay(20, Token);
        Assert.False(connecting.IsCompleted);
        played.EndLookingUp();
        var (status, socket) = await connecting.WaitAsync(s_patience, Token);
        Assert.Equal(Status.Ok, status);
        Assert.Equal(["2001:db8::1", "192.0.2.1", "192.0.2.2"], played.Tried);
        Assert.Equal((2, 0), (played.Closed, played.Watched));          // it signals the right one from the start
        socket.Close();

        played.Silent = "192.0.2.2";
        Assert.True(NetworkAddress.TryParse("192.0.2.2", out var address));
        connecting = network.ConnectAsync(address, 80, 0, Token);
        await Task.Delay(20, Token);
        Assert.False(connecting.IsCompleted);
        played.Open();
        (status, socket) = await connecting.WaitAsync(s_patience, Token);
        Assert.Equal(Status.Ok, status);
        socket.Close();

        played.Addresses = [];
        Assert.Equal((Status.NotFound, null), await network.ConnectAsync("example.com", 80, 0, Token));
        played.LookupAnswer = Status.MissingRights;
        Assert.Equal(Status.MissingRights, (await network.FindAsync("example.com", 0, Token)).Status);
        Assert.Equal("192.0.2.9", Assert.Single((await network.FindAsync("192.0.2.9", 0, Token)).Addresses).ToString());
    }

    [Fact]
    public async Task ReceivingGoesOnWhenSomethingCame()
    {
        var (played, socket) = await OpenAsync();
        var into = new byte[10];
        var receiving = socket.ReceiveAsync(into, 2, 3, 0, Token);
        Assert.False(receiving.IsCompleted);
        played.GiveNow([1, 2, 3, 4, 5]);
        Assert.Equal((Status.Ok, 3), await receiving.WaitAsync(s_patience, Token));
        Assert.Equal([0, 0, 1, 2, 3, 0, 0, 0, 0, 0], into);
        Assert.Equal((Status.Ok, 2), await socket.ReceiveAsync(into, 0, Token));

        Assert.Equal((Status.TimedOut, 0), await socket.ReceiveAsync(into, 20 * Millisecond, Token));
        played.HasFinished = true;
        Assert.Equal((Status.Ok, 0), await socket.ReceiveAsync(into, 0, Token));
        played.Broken = Status.PeerDied;
        Assert.Equal((Status.PeerDied, 0), await socket.ReceiveAsync(into, 0, Token));
        Assert.Equal(Status.InvalidArgument, (await socket.ReceiveAsync([], 0, Token)).Status);
        socket.Close();
    }

    [Fact]
    public async Task SendingGoesOnWhenThereIsRoomAndBothCanWaitTogether()
    {
        var (played, socket) = await OpenAsync();
        for (var i = 0; i < 50; i++)
        {
            played.Room = 0;
            var into = new byte[10];
            var receiving = socket.ReceiveAsync(into, 0, Token);
            var sending = socket.SendAsync([1, 2, 3], 0, Token);
            Assert.False(sending.IsCompleted);
            played.MakeRoom(3);
            Assert.Equal((Status.Ok, 3), await sending.WaitAsync(s_patience, Token));
            Assert.False(receiving.IsCompleted);
            played.GiveNow([9]);
            Assert.Equal((Status.Ok, 1), await receiving.WaitAsync(s_patience, Token));
        }

        played.Room = 2;
        Assert.Equal((Status.TimedOut, 2), await socket.SendAsync([1, 2, 3], 20 * Millisecond, Token));
        socket.Close();
    }

    [Fact]
    public async Task CancellingEndsTheWaitAndLosesNothing()
    {
        var (played, socket) = await OpenAsync();
        using var cancels = new CancellationTokenSource();
        var receiving = socket.ReceiveAsync(new byte[10], 0, cancels.Token);
        cancels.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => receiving.WaitAsync(s_patience, Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => socket.SendAsync([1], 0, cancels.Token));
        Assert.Empty(played.Sent);
        played.GiveNow([1, 2]);
        Assert.Equal((Status.Ok, 2), await socket.ReceiveAsync(new byte[10], 0, Token));
        socket.Close();
        var closed = played.Closed;

        played.Silent = "192.0.2.2";
        using var later = new CancellationTokenSource(20);
        var (network, other) = AppNetworkTests.Start();
        other.Silent = "192.0.2.2";
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => network.ConnectAsync("192.0.2.2", 80, 0, later.Token));
        Assert.Equal((1, closed), (other.Closed, played.Closed));
    }

    [Fact]
    public async Task ASocketThatIsClosedKeepsNobodyWaiting()
    {
        var (_, socket) = await OpenAsync();
        var receiving = socket.ReceiveAsync(new byte[10], 0, Token);
        socket.Close();
        Assert.Equal((Status.InvalidHandle, 0), await receiving.WaitAsync(s_patience, Token));
    }

    [Fact]
    public async Task AThreadThatWaitsGoesOnWhenSomebodyElseAwaits()
    {
        for (var i = 0; i < 30; i++)
        {
            var (network, played) = AppNetworkTests.Start();
            Assert.Equal(Status.Ok, network.Connect("192.0.2.2", 80, 0, out var socket));
            played.Room = 0;
            var (received, sent) = (Status.InvalidArgument, Status.InvalidArgument);
            var receiver = new Thread(() => received = socket.Receive(new byte[10], 0, out _)) { IsBackground = true };
            receiver.Start();
            Thread.Sleep(i % 3);
            var sending = socket.SendAsync([1], 0, Token);
            Assert.Equal(1, played.Watched);
            played.GiveNow([1]);
            Assert.True(receiver.Join(s_patience), $"round {i}: the thread was not told");
            Assert.Equal(Status.Ok, received);
            Assert.Equal(Status.TimedOut, socket.Receive(new byte[10], 5 * Millisecond, out _));
            played.MakeRoom(1);
            Assert.Equal((Status.Ok, 1), await sending.WaitAsync(s_patience, Token));

            // And a thread that begins to wait after that.
            var later = new Thread(() => sent = socket.Send(new byte[1], 0, out _)) { IsBackground = true };
            later.Start();
            Thread.Sleep(i % 3);
            played.MakeRoom(1);
            Assert.True(later.Join(s_patience), $"round {i}: the second thread was not told");
            Assert.Equal((Status.Ok, 1), (sent, played.Watched));
            socket.Close();
        }
    }

    [Fact]
    public async Task ASignalOfTheAppsIsLeftToIt()
    {
        var (network, played) = AppNetworkTests.Start();
        Assert.Equal(Status.Ok, SocketSignal.Create(out var signal));
        Assert.True(NetworkAddress.TryParse("192.0.2.2", out var address));
        Assert.Equal(Status.Ok, network.BeginConnect(address, 80, signal, out var socket));
        Assert.Equal((Status.InvalidArgument, 0), await socket.ReceiveAsync(new byte[1], 0, Token));
        Assert.Equal(0, played.Watched);
        socket.Close();
        signal.Close();
    }

    [Fact]
    public async Task WhatTheNetworkSaysIsPassedOn()
    {
        var (network, played) = AppNetworkTests.Start();
        Assert.Equal(Status.Ok, network.Connect("192.0.2.2", 80, 0, out var socket));
        played.WatchAnswer = Status.PeerDied;
        Assert.Equal((Status.PeerDied, 0), await socket.ReceiveAsync(new byte[1], 0, Token));
        // It is as it was before, for a call that waits.
        played.GiveLater([1]);
        Assert.Equal(Status.Ok, socket.Receive(new byte[1], 0, out _));
        socket.Close();
    }

    [Fact]
    public async Task ThereCanBeMoreSocketsThanBits()
    {
        var all = new List<(AppNetworkTests.PlayedApp Played, TcpSocket Socket, Task<(Status, int)> Receiving)>();
        for (var i = 0; i < 40; i++)
        {
            var (played, socket) = await OpenAsync();
            all.Add((played, socket, socket.ReceiveAsync(new byte[10], 0, Token)));
        }

        for (var i = all.Count - 1; i >= 0; i--)
        {
            all[i].Played.GiveNow([1]);
            Assert.Equal((Status.Ok, 1), await all[i].Receiving.WaitAsync(s_patience, Token));
            Assert.All(all.Take(i), each => Assert.False(each.Receiving.IsCompleted));
            all[i].Socket.Close();
        }
    }

    [Fact]
    public async Task ConnectionsAreAcceptedOnceTheyCome()
    {
        var (network, played) = AppNetworkTests.Start();
        var listener = new PlayedListener();
        played.Listener = listener;
        NativeApi.AllowListening();
        Assert.Equal(Status.Ok, network.ListenTcp(7000, out var server));
        var accepting = server.AcceptAsync(0, Token);
        Assert.False(accepting.IsCompleted);
        listener.Come();
        var (status, socket) = await accepting.WaitAsync(s_patience, Token);
        Assert.Equal(Status.Ok, status);
        var receiving = socket.ReceiveAsync(new byte[10], 0, Token);
        listener.Accepted[0].GiveNow([1, 2]);
        Assert.Equal((Status.Ok, 2), await receiving.WaitAsync(s_patience, Token));
        socket.Close();

        using var cancels = new CancellationTokenSource();
        accepting = server.AcceptAsync(0, cancels.Token);
        cancels.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => accepting);
        listener.Come();
        Assert.Equal(Status.Ok, (await server.AcceptAsync(0, Token)).Status);
        Assert.Equal((Status.TimedOut, null), await server.AcceptAsync(5 * Millisecond, Token));
        server.Close();
    }

    [Fact]
    public async Task MessagesAreReceivedOnceTheyCome()
    {
        var (network, played) = AppNetworkTests.Start();
        var udp = new PlayedUdp();
        played.Udp = udp;
        Assert.Equal(Status.Ok, network.OpenUdp(out var socket));
        var into = new byte[10];
        var receiving = socket.ReceiveAsync(into, 0, Token);
        Assert.False(receiving.IsCompleted);
        udp.Give([7, 8]);
        var (status, received, from, port) = await receiving.WaitAsync(s_patience, Token);
        Assert.Equal((Status.Ok, 2, "192.0.2.7", (ushort)53), (status, received, from.ToString(), port));
        Assert.Equal([7, 8], into[..2]);
        Assert.Equal(Status.TimedOut, (await socket.ReceiveAsync(into, 5 * Millisecond, Token)).Status);
        socket.Close();
    }

    /// <summary>A timer can be a little early by the clock that the limit is measured with (#264). That is no signal.</summary>
    [Fact]
    public async Task NoSignalIsReportedWhereTheTimerIsEarly()
    {
        Assert.Equal(Status.Ok, AsyncSignal.Create(out var signal));
        var wrong = 0;
        for (var i = 0; i < 1000; i++)
            wrong += await signal.WaitAsync(Millisecond, Token) == (Status.TimedOut, 0ul) ? 0 : 1;
        signal.Close();
        Assert.Equal(0, wrong);
    }

    [Fact]
    public async Task ASignalOfAServiceIsAwaited()
    {
        Assert.Equal(Status.Ok, AsyncSignal.Create(out var signal));
        var waiting = signal.WaitAsync(0, Token);
        Assert.False(waiting.IsCompleted);
        signal.Notification.Signal(0b100);
        Assert.Equal((Status.Ok, 0b100ul), await waiting.WaitAsync(s_patience, Token));
        Assert.Equal((Status.TimedOut, 0ul), await signal.WaitAsync(5 * Millisecond, Token));

        // What was signalled before is there.
        signal.Notification.Signal(1);
        Assert.Equal((Status.Ok, 1ul), await signal.WaitAsync(0, Token).WaitAsync(s_patience, Token));
        waiting = signal.WaitAsync(0, Token);
        signal.Close();
        Assert.Equal((Status.InvalidHandle, 0ul), await waiting.WaitAsync(s_patience, Token));

        var all = new List<AsyncSignal>();
        while (AsyncSignal.Create(out var another) == Status.Ok)
            all.Add(another);
        Assert.Equal(16, all.Count);
        for (var i = 0; i < all.Count; i++)
            all[i].Close();
        Assert.Equal(Status.Ok, AsyncSignal.Create(out signal));
        signal.Close();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<(AppNetworkTests.PlayedApp Played, TcpSocket Socket)> OpenAsync()
    {
        var (network, played) = AppNetworkTests.Start();
        var (status, socket) = await network.ConnectAsync("192.0.2.2", 80, 0, Token);
        Assert.Equal(Status.Ok, status);
        return (played, socket);
    }

    private sealed class PlayedListener : ITcpListener
    {
        private Notification _arrived;
        private int _waiting;

        public List<AppNetworkTests.PlayedApp> Accepted { get; } = [];

        public void Come()
        {
            Interlocked.Increment(ref _waiting);
            _arrived.Signal(INetwork.SignalBit);
        }

        public Status Accept(Notification changed, out Endpoint socket)
        {
            socket = default;
            if (_waiting == 0)
                return Status.WouldBlock;
            Interlocked.Decrement(ref _waiting);
            Accepted.Add(new AppNetworkTests.PlayedApp());
            return Accepted[^1].OpenTcp(0, 0, 0, changed, out socket);
        }

        public Status Watch(Notification changed)
        {
            _arrived = changed.ForSignalling(out _);
            return Status.Ok;
        }

        public Status Close() => Status.Ok;
    }

    private sealed class PlayedUdp : IUdpSocket
    {
        private readonly Queue<byte[]> _messages = [];
        private Notification _arrived;

        public void Give(byte[] message)
        {
            lock (_messages)
                _messages.Enqueue(message);
            _arrived.Signal(INetwork.SignalBit);
        }

        public Status Receive(out ulong high, out ulong low, out ushort port, out byte[] data)
        {
            NetworkAddress.TryParse("192.0.2.7", out var from);
            (high, low, port) = (from.High, from.Low, 53);
            lock (_messages)
                return _messages.TryDequeue(out data!) ? Status.Ok : Nothing(out data);
        }

        public Status Watch(Notification changed)
        {
            _arrived = changed.ForSignalling(out _);
            return Status.Ok;
        }

        public Status Send(ulong high, ulong low, ushort port, ReadOnlySpan<byte> data) => Status.Ok;

        public Status SendLong(ulong high, ulong low, ushort port, uint length, MemoryObject buffer, out MemoryObject returned) => throw new NotSupportedException();

        public Status ReceiveLong(MemoryObject buffer, out MemoryObject filled, out ulong high, out ulong low, out ushort port, out uint length) => throw new NotSupportedException();

        public Status Close() => Status.Ok;

        private static Status Nothing(out byte[] data)
        {
            data = [];
            return Status.WouldBlock;
        }
    }
}
