using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace DotKernel.Tests.Integration.Infrastructure;

/// <summary>
/// The network at the guest's card, played by the test (#89): QEMU gives it each frame over a Unix socket, so that nothing leaves the machine and
/// every server says what the test wants. It is 10.0.11.0/24, gives the guest 15 by DHCP, and has a machine at every other address, which
/// answers pings.
/// </summary>
public sealed class PlayedNetwork : IDisposable
{
    public const string Names = "10.0.11.3";
    public const string Time = "10.0.11.4";

    private const string Guest = "10.0.11.15";
    private const string Router = "10.0.11.2";
    private const int EthernetBytes = 14;
    private const int Ipv4Bytes = 20;
    private const int UdpBytes = 8;
    private const int MostFrameBytes = 2048;
    private static readonly byte[] s_card = [0x52, 0x54, 0, 1, 2, 3];

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"dk-net-{Guid.NewGuid():N}.sock");
    private readonly Socket _listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly Func<string, int, byte[], byte[]?> _answer;

    /// <param name="answer">What a machine says to a message of UDP: its address, the port and the message; null for nothing.</param>
    public PlayedNetwork(Func<string, int, byte[], byte[]?> answer)
    {
        _answer = answer;
        _listener.Bind(new UnixDomainSocketEndPoint(_path));
        _listener.Listen(1);
        Played = ServeAsync();
    }

    /// <summary>QEMU's side of it, as the network "net0".</summary>
    public string[] Arguments => ["-netdev", $"stream,id=net0,server=off,addr.type=unix,addr.path={_path}"];

    /// <summary>Ends with the guest, or fails with what went wrong here.</summary>
    public Task Played { get; }

    public void Dispose()
    {
        _listener.Dispose();
        File.Delete(_path);
    }

    private async Task ServeAsync()
    {
        try
        {
            using var socket = await _listener.AcceptAsync();
            await using var stream = new NetworkStream(socket);
            var length = new byte[4];
            while (await stream.ReadAtLeastAsync(length, length.Length, throwOnEndOfStream: false) == length.Length)
            {
                var frame = new byte[BinaryPrimitives.ReadInt32BigEndian(length)];
                if (frame.Length is < EthernetBytes or > MostFrameBytes)
                    throw new InvalidDataException($"a frame of {frame.Length} bytes");
                await stream.ReadExactlyAsync(frame);
                if (Answer(frame) is { } reply)
                    await stream.WriteAsync((byte[])[.. Be32((uint)reply.Length), .. reply]);
            }
        }
        catch (Exception e) when (e is SocketException or IOException or ObjectDisposedException)
        {
            // The guest or the test has ended.
        }
    }

    private byte[]? Answer(byte[] frame) => BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(12)) switch
    {
        0x0806 => AnswerArp(frame),
        0x0800 when frame.Length >= EthernetBytes + Ipv4Bytes + UdpBytes && frame[EthernetBytes] == 0x45 => AnswerIpv4(frame),
        _ => null,
    };

    private static byte[]? AnswerArp(byte[] frame)
    {
        var target = Text(frame, 38);
        if (frame[21] != 1 || target == Guest)
            return null;
        return [.. frame[6..12], .. s_card, 8, 6, .. frame[14..21], 2, .. s_card, .. frame[38..42], .. frame[22..32]];
    }

    private byte[]? AnswerIpv4(byte[] frame)
    {
        var length = BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(EthernetBytes + 2));
        var data = frame[(EthernetBytes + Ipv4Bytes)..(EthernetBytes + length)];
        var to = Text(frame, EthernetBytes + 16);
        switch (frame[EthernetBytes + 9])
        {
            case 1 when data[0] == 8:
                (data[0], data[2], data[3]) = (0, 0, 0);
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), Checksum(data));
                return Packet(frame, to, Guest, 1, data);
            case 17:
                var from = BinaryPrimitives.ReadUInt16BigEndian(data);
                var port = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2));
                if (port == 67)
                    return AnswerDhcp(data[UdpBytes..]) is { } lease ? Packet(frame, Router, "255.255.255.255", 17, Udp(67, 68, lease)) : null;
                return _answer(to, port, data[UdpBytes..]) is { } answer ? Packet(frame, to, Guest, 17, Udp(port, from, answer)) : null;
            default:
                return null;
        }
    }

    // An offer or an acknowledgment, with a server for names and one for the time.
    private static byte[]? AnswerDhcp(byte[] message)
    {
        var kind = message[242];                            // the guest puts it first
        if (kind is not (1 or 3))
            return null;
        var answer = new byte[300];
        message.AsSpan(0, 44).CopyTo(answer);
        answer[0] = 2;
        Address(Guest).CopyTo(answer, 16);
        byte[] options = [99, 130, 83, 99, 53, 1, (byte)(kind == 1 ? 2 : 5), 54, 4, .. Address(Router), 1, 4, 255, 255, 255, 0, 3, 4, .. Address(Router), 6, 4, .. Address(Names), 42, 4, .. Address(Time), 51, 4, 0, 1, 0, 0, 255];
        options.CopyTo(answer, 236);
        return answer;
    }

    private static byte[] Udp(int from, int to, byte[] data) => [.. Be16(from), .. Be16(to), .. Be16(UdpBytes + data.Length), 0, 0, .. data];

    private static byte[] Packet(byte[] asked, string from, string to, byte protocol, byte[] data)
    {
        byte[] header = [0x45, 0, .. Be16(Ipv4Bytes + data.Length), 0, 0, 0, 0, 64, protocol, 0, 0, .. Address(from), .. Address(to)];
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(10), Checksum(header));
        return [.. asked[6..12], .. s_card, 8, 0, .. header, .. data];
    }

    private static ushort Checksum(byte[] data)
    {
        uint sum = 0;
        for (var i = 0; i < data.Length; i++)
            sum += (uint)data[i] << (i % 2 == 0 ? 8 : 0);
        while (sum > ushort.MaxValue)
            sum = (sum & ushort.MaxValue) + (sum >> 16);
        return (ushort)~sum;
    }

    private static string Text(byte[] frame, int at) => new IPAddress(frame.AsSpan(at, 4)).ToString();

    private static byte[] Address(string address) => IPAddress.Parse(address).GetAddressBytes();

    private static byte[] Be16(int value) => [(byte)(value >> 8), (byte)value];

    private static byte[] Be32(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
}
