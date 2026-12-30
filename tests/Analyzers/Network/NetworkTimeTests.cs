using System.Buffers.Binary;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.NetworkSubsystem;
using DotOS.TimeSubsystem;
using Xunit;

namespace DotOS.Tests.Analyzers.Network;

/// <summary>How Time asks time servers (#89), with a network, servers and a clock that the test plays.</summary>
public sealed class NetworkTimeTests
{
    private const ulong Second = StackBench.Second;
    private const ulong Millisecond = Second / 1000;
    private const ulong Hour = 3600 * Second;
    private const ulong ToUnix = 2_208_988_800;
    private const ulong Noon = 1_798_632_000 * Second;       // 2026-12-30 12:00 UTC
    private const string Server = "192.0.2.123";
    private const string Other = "192.0.2.124";

    private readonly World _world = new();

    [Theory]
    [InlineData(0, 0)]
    [InlineData(80, 0)]
    [InlineData(80, 30)]                                    // of which the server had it for 30
    public void TheTimeIsThatOfTheServerAndHalfTheWay(ulong way, ulong held)
    {
        Span<byte> asked = stackalloc byte[SntpMessage.Bytes];
        SntpMessage.Write(asked, 0x0123456789ABCDEF);
        Assert.Equal([0x23, .. new byte[39], 1, 0x23, 0x45, 0x67, 0x89, 0xAB, 0xCD, 0xEF], asked.ToArray());
        var answer = Answer(asked, Noon, Noon + (held * Millisecond));
        Assert.Equal(SntpAnswer.Time, SntpMessage.Read(answer, 0x0123456789ABCDEF, way * Millisecond, out var time));
        Assert.InRange((long)(time - (Noon + (held * Millisecond) + ((way - held) * Millisecond / 2))), -2, 2);
    }

    [Fact]
    public void TheNumbersBeginAgainIn2036()
    {
        var asked = new byte[SntpMessage.Bytes];
        SntpMessage.Write(asked, 5);
        foreach (var year in new[] { 2036, 2037, 2100 })
        {
            var time = (ulong)new DateTimeOffset(year, 12, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds() * Second;
            Assert.Equal(SntpAnswer.Time, SntpMessage.Read(Answer(asked, time, time), 5, 0, out var read));
            Assert.Equal(time, read);
        }
    }

    [Theory]
    [InlineData(0, 0x23, "NotOurs")]                        // a question
    [InlineData(0, 0x25, "NotOurs")]                        // to everybody
    [InlineData(31, 1, "NotOurs")]                          // echoes something else
    [InlineData(0, 0xE4, "Useless")]                        // not synchronised
    [InlineData(1, 0, "Useless")]
    [InlineData(1, 16, "Useless")]
    [InlineData(40, 0xC0, "Useless")]                       // left before it came
    [InlineData(43, 0xFF, "Useless")]                       // the server had it for longer than it took
    public void WhatCannotBeIsNotTaken(int at, byte value, string expected)
    {
        var asked = new byte[SntpMessage.Bytes];
        SntpMessage.Write(asked, 5);
        var answer = Answer(asked, Noon, Noon);
        answer[at] = value;
        Assert.Equal(expected, SntpMessage.Read(answer, 5, Millisecond, out _).ToString());
        Assert.Equal(SntpAnswer.NotOurs, SntpMessage.Read(Answer(asked, Noon, Noon)[..47], 5, 0, out _));
    }

    [Theory]
    [InlineData("DENY", "Refused")]
    [InlineData("RSTR", "Refused")]
    [InlineData("RATE", "Refused")]
    [InlineData("INIT", "Useless")]
    public void AServerCanRefuse(string code, string expected)
    {
        var asked = new byte[SntpMessage.Bytes];
        SntpMessage.Write(asked, 5);
        Assert.Equal(expected, SntpMessage.Read(Refusal(asked, code), 5, 0, out _).ToString());
    }

    [Fact]
    public void TheNetworksServersAreAskedAndNoOthers()
    {
        var time = _world.Start();
        Assert.Equal(_world.Now + (600 * Second), time.Work(false));
        Assert.Empty(_world.Asked);
        _world.Named = [Server];
        time.Work(true);
        Assert.Equal([Server], _world.Asked);
        Assert.Equal(_world.TimeAt(_world.Now), Assert.Single(_world.Taken));

        // Again after some hours, not with each change.
        time.Work(true);
        Assert.Single(_world.Asked);
        _world.Now += 3 * Hour;
        time.Work(false);
        Assert.Single(_world.Asked);
        _world.Now += Hour;
        time.Work(false);
        Assert.Equal(2, _world.Asked.Count);
        Assert.Equal(2, _world.Numbers.Count);

        _world.Named = [Other];
        time.Work(true);
        Assert.Equal([Server, Server, Other], _world.Asked);
        Assert.Equal(_world.Opened, _world.Closed);
    }

    [Fact]
    public void WithoutAnAnswerItAsksLessAndLessOften()
    {
        _world.Named = [Server, Other];
        _world.Silent = [Server, Other];
        var time = _world.Start();
        var waits = new List<ulong>();
        for (var i = 0; i < 12; i++)
        {
            var before = _world.Asked.Count;
            var start = _world.Now;
            while (_world.Asked.Count == before)
                _world.Now = Math.Max(_world.Now, time.Work(false));
            Assert.Equal(before + 2, _world.Asked.Count);
            waits.Add((_world.Now - start) / Second);
        }

        Assert.InRange(waits[0], 56UL, 75UL);
        Assert.InRange(waits[1], 112UL, 140UL);
        Assert.InRange(waits[^1], 12600UL, 14410UL);

        // With news of the network at once, but not all the time.
        _world.Now += 4 * Hour;
        time.Work(false);
        var asked = _world.Asked.Count;
        _world.Silent = [];
        time.Work(true);
        Assert.Equal(asked, _world.Asked.Count);
        _world.Now += 5 * Second;
        time.Work(true);
        Assert.Equal(asked + 1, _world.Asked.Count);
        Assert.Single(_world.Taken);
    }

    [Fact]
    public void AServerThatRefusesIsNotAskedAgain()
    {
        _world.Named = [Server, Other];
        _world.Refusing = [Server];
        var time = _world.Start();
        time.Work(false);
        _world.Now += 4 * Hour;
        time.Work(false);
        Assert.Equal([Server, Other, Other], _world.Asked);
    }

    [Fact]
    public void WhatTheClockDoesNotBelieveIsAskedOfTheNext()
    {
        _world.Named = [Server, Other];
        _world.Believes = _ => _world.Asked.Count == 2;
        _world.Start().Work(false);
        Assert.Equal([Server, Other], _world.Asked);
        Assert.Single(_world.Taken);
    }

    [Fact]
    public void AForgedAnswerDoesNotCount()
    {
        _world.Named = [Server];
        _world.Forged = 3;
        _world.Start().Work(false);
        Assert.Equal(_world.TimeAt(_world.Now), Assert.Single(_world.Taken));
    }

    [Fact]
    public void TheOwnersServersCountInsteadOfTheNetworks()
    {
        _world.Named = [Server];
        _world.Setting = "time.example  2001:db8::1 a!b";
        _world.Silent = ["2001:db8::1"];
        _world.Names["time.example"] = Other;
        var time = _world.Start();
        time.Work(false);
        Assert.Equal([Other], _world.Asked);
        _world.Names.Clear();
        _world.Now += 4 * Hour;
        time.Work(false);
        Assert.Equal([Other, "2001:db8::1"], _world.Asked);
        _world.Setting = "none";
        time.Work(true);
        _world.Now += 24 * Hour;
        time.Work(false);
        Assert.Equal(2, _world.Asked.Count);
        _world.Setting = "";
        time.Work(true);
        Assert.Equal(Server, _world.Asked[^1]);
    }

    private static byte[] Answer(ReadOnlySpan<byte> asked, ulong received, ulong sent) =>
        [0x24, 2, 6, 0xEC, .. new byte[20], .. asked[40..48], .. Stamp(received), .. Stamp(sent)];

    private static byte[] Refusal(ReadOnlySpan<byte> asked, string code)
    {
        var answer = Answer(asked, Noon, Noon);
        answer[1] = 0;
        System.Text.Encoding.ASCII.GetBytes(code, answer.AsSpan(12));
        return answer;
    }

    private static byte[] Stamp(ulong unix)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)((unix / Second) + ToUnix));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), (uint)(((unix % Second << 32) + Second - 1) / Second));
        return bytes;
    }

    // The network, the settings, the socket and the servers behind it.
    private sealed class World : INetwork, IConfig, IUdpSocket
    {
        public Status IsLoaded(out bool isLoaded)
        {
            isLoaded = true;
            return Status.Ok;
        }

        private readonly Random _random = new(1);
        private byte[]? _question;
        private string _to = "";
        private int _forged;

        public ulong Now { get; set; } = 5 * Second;

        public string[] Named { get; set; } = [];

        public string[] Silent { get; set; } = [];

        public string[] Refusing { get; set; } = [];

        public string Setting { get; set; } = "";

        public Dictionary<string, string> Names { get; } = [];

        public int Forged { get; set; }

        public Func<ulong, bool> Believes { get; set; } = _ => true;

        public List<string> Asked { get; } = [];

        public HashSet<ulong> Numbers { get; } = [];

        public List<ulong> Taken { get; } = [];

        public int Opened { get; private set; }

        public int Closed { get; private set; }

        public ulong TimeAt(ulong now) => Noon + now;

        public NetworkTime Start() => new(this, _ => this, this, Notification.Create(out _), () => Now, () => (ulong)_random.NextInt64(), (time, at) =>
        {
            Assert.Equal(Now, at);
            if (Believes(time))
                Taken.Add(time);
            return Believes(time);
        });

        public Status ServerAt(ServerKind kind, uint index, out ulong networkInterface, out ulong high, out ulong low)
        {
            Assert.Equal(ServerKind.Time, kind);
            networkInterface = 2;
            var address = index < Named.Length ? StackBench.Ip(Named[index]) : default;
            (high, low) = (address.High, address.Low);
            return index < Named.Length ? Status.Ok : Status.NotFound;
        }

        public Status Watch(Notification changed) => Status.Ok;

        public Status OpenUdp(ulong high, ulong low, ushort port, Notification arrived, out Endpoint socket, out ushort ownPort)
        {
            Opened++;
            (socket, ownPort) = (default, 50000);
            return Status.Ok;
        }

        public Status Send(ulong high, ulong low, ushort port, ReadOnlySpan<byte> data)
        {
            Assert.Equal(123, port);
            _to = AddressText.Write(high, low);
            _question = data.ToArray();
            _forged = Forged;
            Asked.Add(_to);
            Numbers.Add(BinaryPrimitives.ReadUInt64BigEndian(data[40..]));
            return Status.Ok;
        }

        public Status Receive(out ulong high, out ulong low, out ushort port, out byte[] data)
        {
            var from = StackBench.Ip(_to);
            (high, low, port, data) = (from.High, from.Low, 123, []);
            if (_question == null || Silent.Contains(_to))
            {
                Now += 3 * Second;
                return Status.WouldBlock;
            }

            if (_forged > 0)
            {
                // From another machine, from another port, and without the number.
                data = Answer(_forged == 1 ? new byte[48] : _question, 2 * Noon, 2 * Noon);
                (low, port) = (_forged == 3 ? low + 1 : low, (ushort)(_forged == 2 ? 124 : 123));
                _forged--;
                return Status.Ok;
            }

            data = Refusing.Contains(_to) ? Refusal(_question, "DENY") : Answer(_question, TimeAt(Now), TimeAt(Now));
            _question = null;
            return Status.Ok;
        }

        public Status Close()
        {
            Closed++;
            return Status.Ok;
        }

        public Status Get(string key, out string value)
        {
            Assert.Equal("time-servers", key);
            value = Setting;
            return Status.Ok;
        }

        public Status BeginLookup(string name, AddressKinds kinds, Notification done, out ulong lookup)
        {
            lookup = 1;
            _to = name;
            done.Signal(INetwork.SignalBit);
            return name.Contains('!') ? Status.InvalidArgument : Status.Ok;
        }

        public Status EndLookup(ulong lookup, out LookupResult result, out byte[] addresses)
        {
            addresses = Names.TryGetValue(_to, out var address) ? System.Net.IPAddress.Parse(address).MapToIPv6().GetAddressBytes() : [];
            result = addresses.Length == 0 ? LookupResult.NoAddress : LookupResult.Found;
            return Status.Ok;
        }

        public Status OpenForApp(ulong app, AppAccess access, ReadOnlySpan<byte> ports, Notification life, out Endpoint session) => throw new NotSupportedException();

        public Status EndApp(ulong app) => throw new NotSupportedException();

        public Status NextInterface(ulong after, out ulong number, out string name, out bool isUp, out ulong hardwareAddress, out uint mtu) => throw new NotSupportedException();

        public Status AddressAt(ulong networkInterface, uint index, out ulong high, out ulong low, out uint prefixLength) => throw new NotSupportedException();

        public Status RouteAt(uint index, out ulong networkInterface, out ulong high, out ulong low, out uint prefixLength, out ulong gatewayHigh, out ulong gatewayLow) => throw new NotSupportedException();

        public Status BeginPing(ulong high, ulong low, uint milliseconds, Notification done, out ulong ping) => throw new NotSupportedException();

        public Status EndPing(ulong ping, out PingResult result, out ulong nanoseconds) => throw new NotSupportedException();

        public Status OpenTcp(ulong high, ulong low, ushort port, Notification changed, out Endpoint socket) => throw new NotSupportedException();

        public Status ListenTcp(ulong high, ulong low, ushort port, Notification arrived, out Endpoint listener, out ushort ownPort) => throw new NotSupportedException();

        public Status SendLong(ulong high, ulong low, ushort port, uint length, MemoryObject buffer, out MemoryObject returned) => throw new NotSupportedException();

        public Status ReceiveLong(MemoryObject buffer, out MemoryObject filled, out ulong high, out ulong low, out ushort port, out uint length) => throw new NotSupportedException();

        public Status Section(string name, string schema, out Endpoint section) => throw new NotSupportedException();

        public Status Set(string key, string value) => throw new NotSupportedException();

        public Status SetFor(string section, string key, string value) => throw new NotSupportedException();

        public Status GetFor(string section, string key, out string value) => throw new NotSupportedException();

        public Status Finish(Notification done) => throw new NotSupportedException();
    }
}
