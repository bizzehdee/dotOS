using DotOS.Abi;
using DotOS.Api;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Sdk.Testing;
using DotOS.Tests.Analyzers.Block;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>The sockets of DotOS.Api (#90), against a network that the test plays.</summary>
[Collection(BlockCollection.Name)]
public sealed class AppNetworkTests
{
    private const ulong Millisecond = 1_000_000;

    [Fact]
    public void WithoutThePermissionThereIsNoNetwork()
    {
        using var api = HostApi.Start("app");
        Assert.Equal(Status.NotFound, NativeApi.Network(out var network));
        Assert.Null(network);
    }

    [Fact]
    public void AnAddressIsReadAndWritten()
    {
        Assert.True(NetworkAddress.TryParse("192.0.2.1", out var v4) && v4.IsV4);
        Assert.True(NetworkAddress.TryParse("2001:db8::1", out var v6) && !v6.IsV4);
        Assert.Equal(("192.0.2.1", "2001:db8::1"), (v4.ToString(), v6.ToString()));
        Assert.True(v4.Equals(new NetworkAddress(v4.High, v4.Low)) && !v4.Equals(v6));
        Assert.False(NetworkAddress.TryParse("example.com", out _));
    }

    [Fact]
    public void TheNextAddressIsTriedWhenOneDoesNotAnswer()
    {
        var (network, played) = Start();
        played.Addresses = ["2001:db8::1", "192.0.2.1", "192.0.2.2"];
        played.Silent = "2001:db8::1";
        played.Refusing = "192.0.2.1";
        Assert.Equal(Status.Ok, network.Connect("example.com", 80, 600 * Millisecond, out var socket));
        Assert.Equal(["2001:db8::1", "192.0.2.1", "192.0.2.2"], played.Tried);
        Assert.Equal(2, played.Closed);
        socket.Close();

        // The last one's reason is the one given, and nothing is left open.
        played.Addresses = ["192.0.2.2", "192.0.2.1"];
        played.Silent = "192.0.2.2";
        Assert.Equal(Status.PeerDied, network.Connect("example.com", 80, 100 * Millisecond, out socket));
        Assert.Null(socket);
        Assert.Equal(5, played.Closed);
        played.Addresses = [];
        Assert.Equal(Status.NotFound, network.Connect("example.com", 80, 0, out _));
        played.Result = LookupResult.NoAnswer;
        Assert.Equal(Status.TimedOut, network.Connect("example.com", 80, 0, out _));
        played.Result = LookupResult.NoServer;
        Assert.Equal(Status.WouldBlock, network.Find("example.com", 0, out _));
    }

    [Fact]
    public void WhatDoesNotFitIsKeptForTheNextCall()
    {
        var (network, played) = Start();
        Assert.Equal(Status.Ok, network.Connect("192.0.2.2", 80, 0, out var socket));
        var into = new byte[3];
        Assert.Equal(Status.InvalidArgument, socket.TryReceive([], out _));
        Assert.Equal(Status.WouldBlock, socket.TryReceive(into, out _));
        Assert.Equal(Status.TimedOut, socket.Receive(into, Millisecond, out _));
        played.Give([1, 2, 3, 4, 5]);
        Assert.Equal((Status.Ok, 3), (socket.Receive(into, 0, out var received), received));
        Assert.Equal([1, 2, 3], into);
        Assert.Equal((Status.Ok, 2), (socket.TryReceive(new byte[5000], out received), received));       // before anything newer
        played.Give(new byte[9000]);
        Assert.Equal((Status.Ok, 4096), (socket.TryReceive(new byte[5000], out received), received));
        Assert.Equal((Status.Ok, 4904), (socket.TryReceive(new byte[9000], out received), received));
        socket.Close();
    }

    [Fact]
    public void SendingGoesOnWhenThereIsRoomAgain()
    {
        var live = PageBuffer.Live;
        var (network, played) = Start();
        Assert.Equal(Status.Ok, network.Connect("192.0.2.2", 80, 0, out var socket));
        var data = Enumerable.Range(0, 200_000).Select(i => (byte)(i * 7)).ToArray();
        played.Room = 150_000;
        Assert.Equal(Status.TimedOut, socket.Send(data, 20 * Millisecond, out var sent));
        Assert.Equal(150_000, sent);
        played.Room = 60_000;
        Assert.Equal(Status.Ok, socket.Send(data.AsSpan(sent), 0, out sent));
        Assert.Equal(data, played.Sent);
        played.Broken = Status.PeerDied;
        Assert.Equal((Status.PeerDied, 0), (socket.Send(data, 0, out sent), sent));
        Assert.Equal(Status.PeerDied, socket.TryReceive(new byte[5000], out _));
        socket.Close();
        Assert.Equal(live, PageBuffer.Live);                // none is lost, also when a call fails
    }

    [Fact]
    public void OneThreadReceivesWhileAnotherWaitsToSend()
    {
        // #252: a signal wakes one of the two, which may not be the one that it is for.
        var (network, played) = Start();
        Assert.Equal(Status.Ok, network.Connect("192.0.2.2", 80, 0, out var socket));
        for (var i = 0; i < 40; i++)
        {
            played.Room = 0;
            var (received, sent) = (Status.InvalidArgument, Status.InvalidArgument);
            var receiver = new Thread(() => received = socket.Receive(new byte[10], 0, out _));
            var sender = new Thread(() => sent = socket.Send(new byte[10], 0, out _));
            foreach (var thread in i % 2 == 0 ? new[] { receiver, sender } : [sender, receiver])
            {
                thread.IsBackground = true;
                thread.Start();
                Thread.Sleep(3);
            }

            if (i % 4 < 2)
            {
                played.MakeRoom(10);
                Assert.True(sender.Join(5000), $"round {i}: the one who sends was not told that there is room");
                played.GiveNow([1]);
                Assert.True(receiver.Join(5000));
            }
            else
            {
                played.GiveNow([1]);
                Assert.True(receiver.Join(5000), $"round {i}: the one who receives was not told that something came");
                played.MakeRoom(10);
                Assert.True(sender.Join(5000));
            }

            Assert.Equal((Status.Ok, Status.Ok), (received, sent));
        }

        socket.Close();
    }

    [Fact]
    public void ASharedSignalIsRaisedAgainForTheOthers()
    {
        var (network, played) = Start();
        Assert.Equal(Status.Ok, SocketSignal.Create(out var signal));
        Assert.True(NetworkAddress.TryParse("192.0.2.2", out var address));
        Assert.Equal(Status.Ok, network.BeginConnect(address, 80, signal, out var socket));
        signal.Wait(Millisecond);
        played.GiveLater([1]);
        Assert.Equal(Status.Ok, socket.Receive(new byte[1], 0, out _));
        // It may have been for another socket as well.
        Assert.Equal(Status.Ok, signal.Wait(Millisecond));
        Assert.Equal(Status.TimedOut, signal.Wait(Millisecond));
        socket.Close();
        Assert.Equal(Status.Ok, signal.Raise());            // it is the app's
        signal.Close();
    }

    /// <summary>#254: without room to map it, the buffer is kept with what is in it.</summary>
    [Fact]
    public void WhatCameInABufferThatCannotBeMappedIsThereLater()
    {
        var (network, played) = Start();
        Assert.Equal(Status.Ok, network.Connect("192.0.2.1", 80, 20_000_000_000, out var socket));
        var data = new byte[9000];
        new Random(254).NextBytes(data);
        played.GiveNow(data);
        PageBuffer? elsewhere = null;
        played.Arriving = memory =>
        {
            // Memory that is mapped already is refused, as it is without room.
            elsewhere = PageBuffer.Open(memory, out _);
            return memory;
        };
        var into = new byte[8192];
        Assert.NotEqual(Status.Ok, socket.TryReceive(into, out var received));
        Assert.Equal(0, received);
        Assert.NotEqual(Status.Ok, socket.TryReceive(into, out _));
        elsewhere!.Detach();
        played.Arriving = null;
        // Also into less than it was asked for at first.
        var all = new List<byte>();
        foreach (var length in new[] { 5000, 100, 8192, 8192 })
        {
            Assert.Equal(Status.Ok, socket.TryReceive(into.AsSpan(0, length), out received));
            all.AddRange(into[..received]);
        }

        Assert.Equal(data, all);
        Assert.Equal(Status.WouldBlock, socket.TryReceive(into, out _));
        socket.Close();
    }

    /// <summary>#254: what is lost is not passed over.</summary>
    [Fact]
    public void AConnectionDoesNotGoOnAfterABufferThatNeverCame()
    {
        var (network, played) = Start();
        Assert.Equal(Status.Ok, network.Connect("192.0.2.1", 80, 20_000_000_000, out var socket));
        played.GiveNow(new byte[20_000]);
        played.Arriving = memory =>
        {
            memory.Close();
            return default;
        };
        var into = new byte[8192];
        Assert.Equal(Status.QuotaExceeded, socket.TryReceive(into, out var received));
        Assert.Equal(0, received);
        played.Arriving = null;
        Assert.Equal(Status.QuotaExceeded, socket.TryReceive(into, out _));
        Assert.Equal(Status.QuotaExceeded, socket.TryReceive(into.AsSpan(0, 10), out _));
        Assert.Equal(Status.Ok, socket.TrySend(into, out var sent));
        Assert.Equal(into.Length, sent);
        socket.Close();
    }

    internal static (NetworkAccess Network, PlayedApp Played) Start()
    {
        var api = HostApi.Start("app");
        var played = new PlayedApp();
        api.GrantNetwork(HostIpc.Serve(new AppNetworkDispatcher(played)));
        Assert.Equal(Status.Ok, NativeApi.Network(out var network));
        Assert.Equal(AppAccess.Machine | AppAccess.Local | AppAccess.Internet, network.Reaches);
        return (network, played);
    }

    internal sealed class PlayedApp : IAppNetwork, ITcpSocket
    {
        private readonly List<byte> _received = [];
        private Notification _changed;
        private Notification _done;
        private string _peer = "";

        public string[] Addresses { get; set; } = [];

        public LookupResult Result { get; set; } = LookupResult.Found;

        public string Silent { get; set; } = "";

        public string Refusing { get; set; } = "";

        public List<string> Tried { get; } = [];

        public int Closed { get; private set; }

        public int Room { get; set; } = int.MaxValue;

        public List<byte> Sent { get; } = [];

        public Status Broken { get; set; } = Status.Ok;

        /// <summary>The other side has sent its last.</summary>
        public bool HasFinished { get; set; }

        public Action<byte[]>? OnSent { get; set; }

        public void GiveNow(byte[] data)
        {
            lock (_received)
                _received.AddRange(data);
            _changed.Signal(ITcpSocket.ReadableBit);
        }

        public void Give(byte[] data) => _received.AddRange(data);

        public void MakeRoom(int bytes)
        {
            Room = bytes;
            _changed.Signal(ITcpSocket.WritableBit);
        }

        public void GiveLater(byte[] data)
        {
            var changed = _changed;
            new Thread(() =>
            {
                Thread.Sleep(30);
                lock (_received)
                    _received.AddRange(data);
                changed.Signal(ITcpSocket.ReadableBit);
            }).Start();
        }

        public Status OpenTcp(ulong high, ulong low, ushort port, Notification changed, out Endpoint socket)
        {
            _peer = AddressText.Write(high, low);
            _changed = changed.ForSignalling(out _);
            Tried.Add(_peer);
            socket = HostIpc.Serve(new TcpSocketDispatcher(this));
            return Status.Ok;
        }

        /// <summary>What the next sockets are.</summary>
        public IUdpSocket? Udp { get; set; }

        public ITcpListener? Listener { get; set; }

        public Status OpenUdp(Notification arrived, out Endpoint socket)
        {
            socket = HostIpc.Serve(new UdpSocketDispatcher(Udp ?? throw new NotSupportedException()));
            return Status.Ok;
        }

        public Status ListenTcp(ushort port, Notification arrived, out Endpoint listener)
        {
            listener = HostIpc.Serve(new TcpListenerDispatcher(Listener ?? throw new NotSupportedException()));
            return Status.Ok;
        }

        public Status ListenUdp(ushort port, Notification arrived, out Endpoint socket) => throw new NotSupportedException();

        public Status BeginLookup(string name, AddressKinds kinds, Notification done, out ulong lookup)
        {
            lookup = 1;
            _done = done.ForSignalling(out _);
            return LookupAnswer;
        }

        public Status PingAnswer { get; set; } = Status.Ok;

        public Queue<(PingResult Result, ulong Nanoseconds)> Pings { get; set; } = [];

        public string Pinged { get; private set; } = "";

        public Status BeginPing(ulong high, ulong low, uint milliseconds, Notification done, out ulong ping)
        {
            Pinged = AddressText.Write(high, low);
            ping = 1;
            return PingAnswer;
        }

        public Status EndPing(ulong ping, out PingResult result, out ulong nanoseconds)
        {
            (result, nanoseconds) = Pings.Dequeue();
            return Status.Ok;
        }

        /// <summary>Nothing has come of a lookup yet.</summary>
        public bool IsLookingUp { get; set; }

        public void EndLookingUp()
        {
            IsLookingUp = false;
            _done.Signal(INetwork.SignalBit);
        }

        public void Open()
        {
            Silent = "";
            _changed.Signal(ITcpSocket.WritableBit);
        }

        public Status LookupAnswer { get; set; } = Status.Ok;

        public Status EndLookup(ulong lookup, out LookupResult result, out byte[] addresses)
        {
            result = Result;
            addresses = [];
            if (IsLookingUp)
                return Status.WouldBlock;
            addresses = [.. Addresses.SelectMany(text => System.Net.IPAddress.Parse(text).MapToIPv6().GetAddressBytes())];
            return Status.Ok;
        }

        public Status GetState(out TcpState state, out ulong ownHigh, out ulong ownLow, out ushort ownPort, out ulong high, out ulong low, out ushort port)
        {
            ownHigh = ownLow = high = low = 0;
            ownPort = port = 0;
            state = _peer == Silent ? TcpState.Opening : TcpState.Open;
            return _peer == Refusing ? Status.PeerDied : Status.Ok;
        }

        public Status Send(ReadOnlySpan<byte> data, out uint sent)
        {
            sent = 0;
            if (Broken != Status.Ok)
                return Broken;
            var length = Math.Min(data.Length, Room);
            if (length == 0)
                return Status.WouldBlock;
            Room -= length;
            Sent.AddRange(data[..length]);
            sent = (uint)length;
            OnSent?.Invoke(data[..length].ToArray());
            return Status.Ok;
        }

        public Status SendLong(uint length, MemoryObject buffer, out MemoryObject returned, out uint sent)
        {
            var pages = PageBuffer.Open(buffer, out _);
            var data = new byte[length];
            pages.Read(0, data);
            returned = pages.Detach();
            return Send(data, out sent);
        }

        public Status Receive(out byte[] data)
        {
            data = [];
            if (Broken != Status.Ok)
                return Broken;
            lock (_received)
            {
                data = [.. _received.Take(ITcpSocket.MaxShortBytes)];
                _received.RemoveRange(0, data.Length);
            }

            return data.Length == 0 && !HasFinished ? Status.WouldBlock : Status.Ok;
        }

        public Status ReceiveLong(MemoryObject buffer, out MemoryObject filled, out uint length)
        {
            var pages = PageBuffer.Open(buffer, out _);
            length = 0;
            var status = Broken;
            if (status == Status.Ok)
            {
                lock (_received)
                {
                    length = (uint)Math.Min(_received.Count, pages.Length);
                    pages.Write(0, _received.Take((int)length).ToArray());
                    _received.RemoveRange(0, (int)length);
                }

                status = length == 0 && !HasFinished ? Status.WouldBlock : Status.Ok;
            }

            filled = pages.Detach();
            if (length != 0 && Arriving != null)
                filled = Arriving(filled);
            return status;
        }

        /// <summary>What becomes of a buffer with data on its way back.</summary>
        public Func<MemoryObject, MemoryObject>? Arriving { get; set; }

        public Status Finish() => Status.Ok;

        /// <summary>How often it was called.</summary>
        public int Watched { get; private set; }

        public Status WatchAnswer { get; set; } = Status.Ok;

        public Status Watch(Notification changed)
        {
            Watched++;
            if (WatchAnswer == Status.Ok)
                _changed = changed.ForSignalling(out _);
            return WatchAnswer;
        }

        public Status SetPrompt(bool isPrompt) => Status.Ok;

        public Status SetKeepAlive(uint idleSeconds) => Status.Ok;

        public Status Close()
        {
            Closed++;
            return Status.Ok;
        }
    }
}
