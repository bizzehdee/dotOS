using System.Buffers.Binary;
using System.Net;
using DotKernel.NetworkSubsystem;

namespace DotKernel.Tests.Analyzers.Network;

/// <summary>Frames as the RFCs have them, written without the code under test.</summary>
internal static class Frames
{
    public const ulong Everybody = 0xFFFFFFFFFFFF;

    public static byte[] Ethernet(ulong destination, ulong source, ushort type, byte[] content) => [.. Card(destination), .. Card(source), .. Be16(type), .. content];

    public static byte[] Arp(ushort operation, ulong senderCard, string sender, ulong targetCard, string target, ulong? to = null) =>
        Ethernet(to ?? (operation == 1 ? Everybody : targetCard), senderCard, 0x0806,
            [0, 1, 8, 0, 6, 4, .. Be16(operation), .. Card(senderCard), .. Ip(sender), .. Card(operation == 1 ? 0 : targetCard), .. Ip(target)]);

    public static byte[] Ipv4(string source, string destination, byte protocol, byte[] data, ushort identification = 7, int offset = 0, bool hasMore = false, byte[]? options = null)
    {
        byte[] all = options ?? [];
        var headerBytes = 20 + all.Length;
        byte[] header = [(byte)(0x40 | (headerBytes / 4)), 0, .. Be16((ushort)(headerBytes + data.Length)), .. Be16(identification), .. Be16((ushort)((offset / 8) | (hasMore ? 0x2000 : 0))), 64, protocol, 0, 0, .. Ip(source), .. Ip(destination), .. all];
        PutChecksum(header, 10);
        return [.. header, .. data];
    }

    public static byte[] Icmp(byte type, byte code, byte[] afterChecksum)
    {
        byte[] message = [type, code, 0, 0, .. afterChecksum];
        PutChecksum(message, 2);
        return message;
    }

    public static byte[] Udp(string source, string destination, ushort sourcePort, ushort destinationPort, byte[] data, bool hasChecksum = true)
    {
        var length = (ushort)(8 + data.Length);
        byte[] message = [.. Be16(sourcePort), .. Be16(destinationPort), .. Be16(length), 0, 0, .. data];
        if (hasChecksum)
        {
            byte[] all = [.. Ip(source), .. Ip(destination), 0, 17, .. Be16(length), .. message];
            var sum = Checksum(all);
            BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(6), sum == 0 ? (ushort)0xFFFF : sum);
        }

        return message;
    }

    /// <summary>What is in a UDP message, after its length and checksum were checked.</summary>
    public static byte[] UdpDataOf(byte[] frame, out string source, out string destination, out ushort sourcePort, out ushort destinationPort)
    {
        var message = DataOf(frame, out source, out destination, out _);
        Xunit.Assert.Equal(17, frame[23]);
        sourcePort = BinaryPrimitives.ReadUInt16BigEndian(message);
        destinationPort = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(2));
        Xunit.Assert.Equal(Udp(source, destination, sourcePort, destinationPort, message[8..]), message);
        return message[8..];
    }

    public static byte[] Tcp(string source, string destination, ushort sourcePort, ushort destinationPort, uint sequence, uint acknowledgment, TcpFlags flags, ushort window, byte[] data, byte[]? options = null)
    {
        byte[] all = options ?? [];
        byte[] message = [.. Be16(sourcePort), .. Be16(destinationPort), .. Be32(sequence), .. Be32(acknowledgment), (byte)((20 + all.Length) / 4 << 4), (byte)flags, .. Be16(window), 0, 0, 0, 0, .. all, .. data];
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(16), Checksum([.. Ip(source), .. Ip(destination), 0, 6, .. Be16((ushort)message.Length), .. message]));
        return message;
    }

    /// <summary>From the peer to the machine, at the frame's level too.</summary>
    public static byte[] FromPeer(byte[] packet, ulong? to = null) => Ethernet(to ?? StackBench.OwnCard, StackBench.PeerCard, 0x0800, packet);

    public static ushort Checksum(ReadOnlySpan<byte> bytes)
    {
        uint sum = 0;
        for (var i = 0; i < bytes.Length; i++)
            sum += (uint)bytes[i] << (i % 2 == 0 ? 8 : 0);
        while (sum > 0xFFFF)
            sum = (sum & 0xFFFF) + (sum >> 16);
        return (ushort)~sum;
    }

    public static ushort TypeOf(byte[] frame) => BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(12));

    public static ulong To(byte[] frame) => DotKernel.NetworkSubsystem.Ethernet.ReadAddress(frame);

    /// <summary>What is in the IPv4 packet of a frame, after its header was checked.</summary>
    public static byte[] DataOf(byte[] frame, out string source, out string destination, out int fragment)
    {
        var packet = frame.AsSpan(14);
        Xunit.Assert.Equal(0x45, packet[0]);
        Xunit.Assert.Equal(0, Checksum(packet[..20]));
        Xunit.Assert.Equal(packet.Length, BinaryPrimitives.ReadUInt16BigEndian(packet[2..]));
        fragment = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        source = new IPAddress(packet[12..16]).ToString();
        destination = new IPAddress(packet[16..20]).ToString();
        return packet[20..].ToArray();
    }

    public static byte[] Ipv6(string source, string destination, byte next, byte[] data, byte hopLimit = 64) =>
        [0x60, 0, 0, 0, .. Be16((ushort)data.Length), next, hopLimit, .. Ip(source), .. Ip(destination), .. data];

    public static byte[] Icmp6(string source, string destination, byte type, byte code, byte[] afterChecksum) =>
        WithChecksum6(source, destination, 58, [type, code, 0, 0, .. afterChecksum], 2);

    public static byte[] Udp6(string source, string destination, ushort sourcePort, ushort destinationPort, byte[] data) =>
        WithChecksum6(source, destination, 17, [.. Be16(sourcePort), .. Be16(destinationPort), .. Be16((ushort)(8 + data.Length)), 0, 0, .. data], 6);

    /// <summary>From the peer's card; to the group's if the packet is for one.</summary>
    public static byte[] FromPeer6(byte[] packet, ulong card = StackBench.PeerCard) =>
        [.. packet[24] == 0xFF ? [0x33, 0x33, .. packet[36..40]] : Card(StackBench.OwnCard), .. Card(card), .. Be16(0x86DD), .. packet];

    /// <summary>What is in the IPv6 packet of a frame, behind any headers for the way.</summary>
    public static byte[] DataOf6(byte[] frame, out string source, out string destination, out byte next, out byte hopLimit)
    {
        Xunit.Assert.Equal(0x86DD, TypeOf(frame));
        var packet = frame[14..];
        Xunit.Assert.Equal(packet.Length - 40, BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(4)));
        source = new IPAddress(packet[8..24]).ToString();
        destination = new IPAddress(packet[24..40]).ToString();
        (next, hopLimit) = (packet[6], packet[7]);
        if (packet[24] == 0xFF)
            Xunit.Assert.Equal([0x33, 0x33, .. packet[36..40]], frame[..6]);
        var data = packet[40..];
        if (next == 0)
        {
            Xunit.Assert.Equal(new byte[] { 0, 5, 2, 0, 0, 1, 0 }, data[1..8]);        // a router is to look at it
            (next, data) = (data[0], data[8..]);
        }

        if (next == 58)
            Xunit.Assert.Equal(Icmp6(source, destination, data[0], data[1], data[4..]), data);
        return data;
    }

    private static byte[] WithChecksum6(string source, string destination, byte protocol, byte[] message, int at)
    {
        var sum = Checksum([.. Ip(source), .. Ip(destination), 0, 0, .. Be16((ushort)message.Length), 0, 0, 0, protocol, .. message]);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(at), sum == 0 && protocol == 17 ? (ushort)0xFFFF : sum);
        return message;
    }

    public static byte[] Bytes(int count, int seed = 0) => [.. Enumerable.Range(0, count).Select(i => (byte)((i * 13) + seed + (i >> 8)))];

    public static byte[] Card(ulong address) => [.. Enumerable.Range(0, 6).Select(i => (byte)(address >> (8 * i)))];

    public static byte[] Ip(string address) => IPAddress.Parse(address).GetAddressBytes();

    private static byte[] Be16(ushort value) => [(byte)(value >> 8), (byte)value];

    public static byte[] Be32(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static void PutChecksum(byte[] bytes, int at) => BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(at), Checksum(bytes));
}
