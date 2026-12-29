using System.Buffers.Binary;
using System.Net;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.NetworkSubsystem;
using Xunit;

namespace DotKernel.Tests.Analyzers.Network;

/// <summary>The search for the addresses of names (#89), with servers that the test plays.</summary>
public sealed class DnsTests
{
    private const string Server = "192.0.2.53";
    private const string Second = "192.0.2.54";
    private const string Own = "192.0.2.77";
    private const string Name = "www.example.com";
    private const ulong Seconds = StackBench.Second;

    [Theory]
    [InlineData("www.Example.COM", "www.example.com")]
    [InlineData("example.com.", "example.com")]
    [InlineData("router", "router")]
    [InlineData("_a-1.x", "_a-1.x")]
    [InlineData("1.2.3.4a", "1.2.3.4a")]
    [InlineData("123456789012345678901234567890123456789012345678901234567890abc.x", "123456789012345678901234567890123456789012345678901234567890abc.x")]
    [InlineData("1234567890123456789012345678901234567890123456789012345678901234.x", null)]
    [InlineData("", null)]
    [InlineData(".", null)]
    [InlineData("a..b", null)]
    [InlineData(".a", null)]
    [InlineData("a..", null)]
    [InlineData("a b", null)]
    [InlineData("a\0b", null)]
    [InlineData("bücher.example", null)]
    [InlineData("1.2.3.4", null)]
    [InlineData("::1", null)]
    public void OnlyNamesAreAskedFor(string text, string? expected)
    {
        Assert.Equal(expected != null, DnsName.TryNormalize(text, out var name));
        Assert.Equal(expected ?? "", name);
        if (expected == null)
            return;
        // They go into a message and come out again.
        var bytes = new byte[DnsName.MostBytes + 1];
        var at = 0;
        var length = DnsName.Write(bytes, name);
        Assert.True(DnsName.TryRead(bytes.AsSpan(0, length), ref at, out var read));
        Assert.Equal((name, length), (read, at));
    }

    [Fact]
    public void ANameHasALimit()
    {
        var longest = string.Join('.', Enumerable.Repeat(new string('a', 63), 3)) + "." + new string('b', 61);
        Assert.True(DnsName.TryNormalize(longest, out var name));
        var bytes = new byte[DnsName.MostBytes];
        Assert.Equal(DnsName.MostBytes, DnsName.Write(bytes, name));
        var at = 0;
        Assert.True(DnsName.TryRead(bytes, ref at, out var read));
        Assert.Equal(longest, read);
        Assert.False(DnsName.TryNormalize(longest + "b", out _));
        at = 0;
        Assert.False(DnsName.TryRead([1, (byte)'x', .. bytes], ref at, out _));
    }

    [Fact]
    public void AnAnswerIsFoundAndRemembered()
    {
        var bench = DhcpTests.BoundWith([Server], []);
        var lookup = Begin(bench, AddressKinds.V4);
        var question = Assert.Single(Questions(bench));
        Assert.Equal((Server, Name, 1), (question.To, question.Name, question.Type));
        Assert.Equal(0x0100, question.Flags);
        Answer(bench, question, Record(Name, 1, 300, Frames.Ip("198.51.100.7")), Record(Name, 1, 60, Frames.Ip("198.51.100.8")));
        AssertFound(lookup, "198.51.100.7", "198.51.100.8");
        bench.Stack.Resolver.End(lookup);

        // For as long as the shortest of them says.
        bench.Pass(59 * Seconds);
        AssertFound(Begin(bench, AddressKinds.V4), "198.51.100.7", "198.51.100.8");
        Assert.Empty(Questions(bench));
        bench.Pass(1 * Seconds);
        Assert.True(Begin(bench, AddressKinds.V4).IsWaiting);
        var next = Assert.Single(Questions(bench));
        Assert.NotEqual((question.Number, question.Port), (next.Number, next.Port));
        Assert.Equal(0, bench.Lost);
    }

    [Fact]
    public void BothKindsAreAskedForAndWhatCanBeReachedComesFirst()
    {
        var bench = DhcpTests.BoundWith([Server], []);
        var lookup = Begin(bench);
        var questions = Questions(bench);
        Assert.Equal([28, 1], questions.Select(question => question.Type));
        Assert.NotEqual(questions[0].Port, questions[1].Port);
        Answer(bench, questions[0], Record(Name, 28, 300, Frames.Ip("2001:db8::7")));
        Assert.True(lookup.IsWaiting);
        Answer(bench, questions[1], Record(Name, 1, 300, Frames.Ip("198.51.100.7")));
        // There is no way over IPv6 here.
        AssertFound(lookup, "198.51.100.7", "2001:db8::7");
    }

    [Fact]
    public void AliasesAreFollowedInTheAnswer()
    {
        var bench = DhcpTests.BoundWith([Server], []);
        var lookup = Begin(bench, AddressKinds.V4);
        // The records come in any order; those of others do not count.
        Answer(bench, Assert.Single(Questions(bench)), Record("b.example", 1, 300, Frames.Ip("198.51.100.9")), Record("a.example", 5, 20, Labels("B.example")), Record("other.example", 1, 5, Frames.Ip("203.0.113.1")),
            Record(Name, 5, 300, Labels("a.example")));
        AssertFound(lookup, "198.51.100.9");
        bench.Pass(20 * Seconds);
        var again = Begin(bench, AddressKinds.V4);
        Assert.True(again.IsWaiting);

        // In a circle they lead nowhere.
        Answer(bench, Assert.Single(Questions(bench)), Record(Name, 5, 300, Labels("a.example")), Record("a.example", 5, 300, Labels(Name)));
        Assert.Equal(LookupResult.NoAddress, Ended(again, bench).Result);
    }

    [Fact]
    public void WhatLeadsBackToThisMachineIsLeftOut()
    {
        var bench = DhcpTests.BoundWith([Server], []);
        var lookup = Begin(bench);
        var questions = Questions(bench);
        Answer(bench, questions[0], [.. new[] { "::1", "::", "::ffff:198.51.100.1", "ff02::1", "::7f00:1" }.Select(address => Record(Name, 28, 300, IPAddress.Parse(address).GetAddressBytes()))]);
        Answer(bench, questions[1], [.. new[] { "127.0.0.1", "0.0.0.0", "0.1.2.3", "224.0.0.1", "255.255.255.255" }.Select(address => Record(Name, 1, 300, Frames.Ip(address)))]);
        Assert.Equal((LookupResult.NoAddress, 0), (lookup.Result, lookup.Addresses.Count));
        Assert.False(lookup.IsWaiting);
    }

    [Theory]
    [InlineData(3, 600, 120, 120)]
    [InlineData(0, 60, 86400, 60)]
    [InlineData(3, 86400, 86400, 3600)]                     // an hour at most
    [InlineData(3, 0, 0, 0)]
    public void ThatThereIsNothingIsRememberedToo(int result, uint seconds, uint least, int expected)
    {
        var bench = DhcpTests.BoundWith([Server], []);
        var lookup = Begin(bench, AddressKinds.V4);
        byte[] authority = [.. Labels("ns.example.com"), .. Labels("some-body.example.com"), .. new byte[16], .. Frames.Be32(least)];
        Reply(bench, Assert.Single(Questions(bench)), (ushort)(0x8180 | result), [], [Record("example.com", 6, seconds, authority)]);
        Assert.Equal((false, LookupResult.NoAddress), (lookup.IsWaiting, lookup.Result));
        if (expected != 0)
        {
            bench.Pass((ulong)(expected - 1) * Seconds);
            Assert.False(Begin(bench, AddressKinds.V4).IsWaiting);
            bench.Pass(Seconds);
        }

        Assert.True(Begin(bench, AddressKinds.V4).IsWaiting);
    }

    [Fact]
    public void AnAnswerCountsOnlyFromWhoWasAskedToWhatWasAsked()
    {
        var bench = DhcpTests.BoundWith([Server, Second], []);
        var lookup = Begin(bench, AddressKinds.V4);
        var question = Assert.Single(Questions(bench));
        var record = Record(Name, 1, 300, Frames.Ip("203.0.113.66"));
        Answer(bench, question with { Number = (ushort)(question.Number + 1) }, record);
        Answer(bench, question with { Port = (ushort)(question.Port ^ 1) }, record);
        Answer(bench, question with { To = Second }, record);
        Answer(bench, question with { Name = "www.example.org" }, record);
        Answer(bench, question with { Type = 28 }, record);
        Reply(bench, question, 0x0100, [record], []);       // a question
        Reply(bench, question, 0x8180, [record], [], from: 54);
        Assert.True(lookup.IsWaiting);
        Answer(bench, question, Record(Name, 1, 300, Frames.Ip("198.51.100.7")));
        AssertFound(lookup, "198.51.100.7");
        // Nobody listens there any more.
        Answer(bench, question, record);
        AssertFound(Begin(bench, AddressKinds.V4), "198.51.100.7");
    }

    [Fact]
    public void TwoThatWantTheSameShareTheQuestion()
    {
        var bench = DhcpTests.BoundWith([Server], []);
        var first = Begin(bench, AddressKinds.V4);
        var second = Begin(bench, AddressKinds.V4);
        var question = Assert.Single(Questions(bench));
        bench.Stack.Resolver.End(first);
        Answer(bench, question, Record(Name, 1, 300, Frames.Ip("198.51.100.7")));
        AssertFound(second, "198.51.100.7");
    }

    [Fact]
    public void ASilentServerIsFollowedByTheNextAndThenThereIsNoAnswer()
    {
        var bench = DhcpTests.BoundWith([Server, Second], []);
        var lookup = Begin(bench, AddressKinds.V4);
        var asked = new List<(string, int)>();
        var ports = new HashSet<ushort>();
        var start = bench.Now;
        while (lookup.IsWaiting)
        {
            foreach (var question in Questions(bench))
            {
                asked.Add((question.To, (int)((bench.Now - start) / Seconds)));
                Assert.True(ports.Add(question.Port));
            }

            bench.Pass(Seconds);
        }

        Assert.Equal([(Server, 0), (Second, 2), (Server, 4), (Second, 8), (Server, 12)], asked);
        Assert.Equal(LookupResult.NoAnswer, lookup.Result);
        Assert.Equal(20UL, (bench.Now - start) / Seconds);
        Assert.True(Begin(bench, AddressKinds.V4).IsWaiting);       // that is not remembered
    }

    [Fact]
    public void AServerThatCannotSayIsFollowedByTheNextAtOnce()
    {
        var bench = DhcpTests.BoundWith([Server, Second], []);
        var lookup = Begin(bench, AddressKinds.V4);
        Reply(bench, Assert.Single(Questions(bench)), 0x8182, [], []);
        var next = Assert.Single(Questions(bench));
        Assert.Equal(Second, next.To);
        Reply(bench, next, 0x8185, [], []);
        Assert.Equal((false, LookupResult.NoAnswer), (lookup.IsWaiting, lookup.Result));
        Assert.Empty(Questions(bench));
    }

    [Fact]
    public void WithoutAServerThereIsNoAnswerAndWithAnotherAllIsForgotten()
    {
        var bench = new StackBench();
        Assert.Equal(LookupResult.NoServer, Ended(Begin(bench), bench).Result);

        bench = DhcpTests.BoundWith([Server], []);
        Begin(bench, AddressKinds.V4);
        Answer(bench, Assert.Single(Questions(bench)), Record(Name, 1, 300, Frames.Ip("198.51.100.7")));
        var other = bench.Stack.Resolver.Begin("other.example", AddressKinds.V4, out _)!;
        Assert.Single(Questions(bench));
        bench.Stack.SetLink(bench.Card, false, bench.Now);
        bench.Pass(0);
        Assert.Equal((false, LookupResult.NoServer), (other.IsWaiting, other.Result));
        Assert.Equal(LookupResult.NoServer, Ended(Begin(bench, AddressKinds.V4), bench).Result);
    }

    [Fact]
    public void SomeNamesAreNeverSent()
    {
        var bench = DhcpTests.BoundWith([Server], []);
        AssertFound(bench.Stack.Resolver.Begin("LocalHost", AddressKinds.Both, out _)!, "::1", "127.0.0.1");
        AssertFound(bench.Stack.Resolver.Begin("a.localhost.", AddressKinds.V4, out _)!, "127.0.0.1");
        foreach (var name in new[] { "printer.local", "local", "x.invalid", "abc.onion" })
            Assert.Equal(LookupResult.NoAddress, Ended(bench.Stack.Resolver.Begin(name, AddressKinds.Both, out _)!, bench).Result);
        Assert.Empty(Questions(bench));
        Assert.True(bench.Stack.Resolver.Begin("notlocal", AddressKinds.V4, out _)!.IsWaiting);
    }

    [Fact]
    public void ThereIsALimit()
    {
        var bench = DhcpTests.BoundWith([Server], []);
        Status status;
        var count = 0;
        for (; bench.Stack.Resolver.Begin("n" + count, AddressKinds.Both, out status) != null; count++)
        {
        }

        Assert.Equal((16, Status.QuotaExceeded), (count, status));
        Assert.Null(bench.Stack.Resolver.Begin("a b", AddressKinds.V4, out status));
        Assert.Equal(Status.InvalidArgument, status);
        Assert.Null(bench.Stack.Resolver.Begin("a", 0, out status));
        Assert.Equal(Status.InvalidArgument, status);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(1000)]
    public void AnAnswerThatWasCutOffIsAskedForOverTcp(int piece)
    {
        var bench = DhcpTests.BoundWith([Server], []);
        var lookup = Begin(bench, AddressKinds.V4);
        Reply(bench, Assert.Single(Questions(bench)), 0x8380, [], []);
        var tcp = new Tcp53(bench);
        var asked = tcp.Accept();
        Assert.Equal(asked.Length - 2, BinaryPrimitives.ReadUInt16BigEndian(asked));
        var question = Question.Read(asked[2..], Server, 0);
        Assert.Equal((Name, 1), (question.Name, question.Type));
        var addresses = Enumerable.Range(1, 40).Select(i => $"198.51.100.{i}").ToArray();
        var answer = Message(question, 0x8180, [.. addresses.Select(address => Record(Name, 1, 300, Frames.Ip(address)))], []);
        byte[] stream = [(byte)(answer.Length >> 8), (byte)answer.Length, .. answer];
        for (var at = 0; at < stream.Length; at += piece)
        {
            Assert.True(lookup.IsWaiting);
            tcp.Send(stream[at..Math.Min(at + piece, stream.Length)]);
        }

        AssertFound(lookup, addresses[..16]);
        Assert.Equal(0, bench.Lost);
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xFF, 1 })]              // more than anybody needs
    [InlineData(new byte[] { 0, 3, 1, 2, 3 })]
    [InlineData(new byte[] { 0, 0 })]
    [InlineData(null)]                                      // never opens
    public void NonsenseOverTcpIsAsGoodAsNoAnswer(byte[]? stream)
    {
        var bench = DhcpTests.BoundWith([Server], []);
        var lookup = Begin(bench, AddressKinds.V4);
        Reply(bench, Assert.Single(Questions(bench)), 0x8380, [], []);
        if (stream != null)
        {
            var tcp = new Tcp53(bench);
            tcp.Accept();
            tcp.Send(stream);
        }
        else
        {
            bench.Pass(20 * Seconds);
        }

        Assert.Equal((false, LookupResult.NoAnswer), (lookup.IsWaiting, lookup.Result));
    }

    [Fact]
    public void DamagedAnswersDoNoHarm()
    {
        var random = new Random(89);
        var question = new Question(Server, 5000, 77, 0x0100, Name, 1);
        byte[] authority = [.. Labels("ns.example.com"), .. Labels("a.example.com"), .. new byte[20]];
        // With names that point to earlier ones, as servers write them.
        byte[] whole = [.. Message(question, 0x8180, [], []), 0xC0, 12, 0, 5, 0, 1, 0, 0, 1, 0, 0, 4, 1, (byte)'a', 0xC0, 16, 0xC0, 45, 0, 1, 0, 1, 0, 0, 1, 0, 0, 4, 198, 51, 100, 7, .. Record("example.com", 6, 60, authority)];
        (whole[7], whole[9]) = (2, 1);
        var addresses = new List<IpAddress>();
        Assert.Equal(DnsAnswer.Addresses, DnsMessage.Read(whole, 77, Name, DnsType.V4, addresses, out var seconds));
        Assert.Equal((StackBench.Ip("198.51.100.7"), 256u), (Assert.Single(addresses), seconds));
        for (var i = 0; i < 300_000; i++)
        {
            var message = (byte[])whole.Clone();
            for (var damage = random.Next(1, 4); damage > 0; damage--)
                message[random.Next(message.Length)] = (byte)(random.Next(3) == 0 ? 0xC0 : random.Next(256));
            addresses.Clear();
            DnsMessage.Read(random.Next(3) == 0 ? message[..random.Next(message.Length)] : message, 77, Name, DnsType.V4, addresses, out _);
            Assert.All(addresses, address => Assert.True(address.CanBeAnother && address.IsV4));
        }
    }

    [Theory]
    [InlineData(new byte[] { 0xC0, 0 })]                    // to itself
    [InlineData(new byte[] { 0xC0, 2, 0 })]                 // forwards
    [InlineData(new byte[] { 1, 97, 0xC0, 0 })]             // round and round
    [InlineData(new byte[] { 0xC0 })]
    [InlineData(new byte[] { 0x40, 0 })]
    [InlineData(new byte[] { 5, 97, 0 })]
    [InlineData(new byte[] { 1, 97 })]
    [InlineData(new byte[] { })]
    public void ADamagedNameIsNotRead(byte[] message)
    {
        var at = 0;
        Assert.False(DnsName.TryRead(message, ref at, out _));
    }

    private static Lookup Begin(StackBench bench, AddressKinds kinds = AddressKinds.Both)
    {
        bench.Stack.SetTime(bench.Now);
        var lookup = bench.Stack.Resolver.Begin(Name, kinds, out var status);
        Assert.Equal(Status.Ok, status);
        return lookup!;
    }

    private static Lookup Ended(Lookup lookup, StackBench bench)
    {
        bench.Pass(0);
        Assert.False(lookup.IsWaiting);
        return lookup;
    }

    private static void AssertFound(Lookup lookup, params string[] addresses)
    {
        Assert.Equal((false, LookupResult.Found), (lookup.IsWaiting, lookup.Result));
        Assert.Equal(addresses.Select(StackBench.Ip), lookup.Addresses);
    }

    private static Question[] Questions(StackBench bench)
    {
        var sent = bench.Sent();
        foreach (var server in new[] { Server, Second })
        {
            if (sent.Any(frame => Frames.TypeOf(frame) == 0x0806 && frame[38..42].SequenceEqual(Frames.Ip(server))))
                bench.Introduce(server, StackBench.PeerCard);
        }

        return [.. sent.Concat(bench.Sent()).Where(frame => Frames.TypeOf(frame) == 0x0800 && frame[23] == 17).Select(Question.Read)];
    }

    private static void Answer(StackBench bench, Question question, params byte[][] records) => Reply(bench, question, 0x8180, records, []);

    private static void Reply(StackBench bench, Question question, ushort flags, byte[][] answers, byte[][] authorities, ushort from = 53)
    {
        bench.Receive(Frames.FromPeer(Frames.Ipv4(question.To, Own, 17, Frames.Udp(question.To, Own, from, question.Port, Message(question, flags, answers, authorities)))));
        bench.Pass(0);
    }

    private static byte[] Message(Question question, ushort flags, byte[][] answers, byte[][] authorities) =>
        [.. Be16(question.Number), .. Be16(flags), 0, 1, .. Be16((ushort)answers.Length), .. Be16((ushort)authorities.Length), 0, 0, .. Labels(question.Name), .. Be16((ushort)question.Type), 0, 1, .. answers.SelectMany(a => a), .. authorities.SelectMany(a => a)];

    private static byte[] Record(string name, ushort type, uint seconds, byte[] data) => [.. Labels(name), .. Be16(type), 0, 1, .. Frames.Be32(seconds), .. Be16((ushort)data.Length), .. data];

    private static byte[] Labels(string name) => [.. name.Split('.').SelectMany(label => (byte[])[(byte)label.Length, .. label.Select(c => (byte)c)]), 0];

    private static byte[] Be16(ushort value) => [(byte)(value >> 8), (byte)value];

    private sealed record Question(string To, ushort Port, ushort Number, int Flags, string Name, int Type)
    {
        public static Question Read(byte[] frame)
        {
            var message = Frames.UdpDataOf(frame, out _, out var to, out var port, out var destination);
            Assert.Equal(53, destination);
            return Read(message, to, port);
        }

        public static Question Read(byte[] message, string to, ushort port)
        {
            Assert.Equal(new byte[] { 0, 1, 0, 0, 0, 0, 0, 0 }, message[4..12]);
            var labels = new List<string>();
            var at = 12;
            for (; message[at] != 0; at += message[at] + 1)
                labels.Add(System.Text.Encoding.ASCII.GetString(message, at + 1, message[at]));
            Assert.Equal(at + 5, message.Length);
            return new Question(to, port, BinaryPrimitives.ReadUInt16BigEndian(message), BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(2)), string.Join('.', labels), message[at + 2]);
        }
    }

    /// <summary>The server's side of one connection.</summary>
    private sealed class Tcp53(StackBench bench)
    {
        private ushort _port;
        private uint _sequence = 1000;
        private uint _received;

        /// <summary>Opens it, and gives what was asked.</summary>
        public byte[] Accept()
        {
            var open = Take();
            _port = BinaryPrimitives.ReadUInt16BigEndian(open);
            _received = BinaryPrimitives.ReadUInt32BigEndian(open.AsSpan(4)) + 1;
            Give(TcpFlags.Synchronize | TcpFlags.Acknowledge, []);
            _sequence++;
            byte[] asked;
            do
                asked = Take();
            while (asked.Length == 0);
            asked = asked[(asked[12] >> 4 << 2)..];
            _received += (uint)asked.Length;
            return asked;
        }

        public void Send(byte[] data)
        {
            Give(TcpFlags.Acknowledge | TcpFlags.Push, data);
            _sequence += (uint)data.Length;
        }

        private void Give(TcpFlags flags, byte[] data)
        {
            bench.Receive(Frames.FromPeer(Frames.Ipv4(Server, Own, 6, Frames.Tcp(Server, Own, 53, _port, _sequence, _received, flags, 65535, data))));
            bench.Pass(0);
        }

        // The last segment with data, or else the last.
        private byte[] Take()
        {
            var segments = bench.Sent().Where(frame => Frames.TypeOf(frame) == 0x0800 && frame[23] == 6).Select(frame => Frames.DataOf(frame, out _, out _, out _)).ToArray();
            return segments.LastOrDefault(segment => segment.Length > segment[12] >> 4 << 2) ?? segments.LastOrDefault() ?? throw new InvalidOperationException("nothing was sent");
        }
    }
}
