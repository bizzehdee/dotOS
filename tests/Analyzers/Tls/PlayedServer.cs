using System.Security.Cryptography;
using DotKernel.Crypto;
using DotKernel.Tls;

namespace DotKernel.Tests.Analyzers.Tls;

/// <summary>
/// A server of TLS 1.3 that does what it is told (#93), also what no real one does. Its keys come from the library's own classes: that those are right show the recorded
/// handshakes and .NET's server.
/// </summary>
internal sealed class PlayedServer
{
    private static readonly byte[] s_privateKey = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private static readonly byte[] s_publicKey = X25519.PublicKey(s_privateKey)!;

    private readonly ByteQueue _incoming = new();
    private readonly List<byte> _transcript = [];
    private RecordKeys? _reading;
    private RecordKeys? _writing;
    private byte[] _clientSecret = [];

    public ushort Suite { get; init; } = CipherSuite.ChaCha20Poly1305;

    /// <summary>Changes a message of the server's, by its type, before it is counted in and sent.</summary>
    public Func<byte, byte[], byte[]>? Change { get; init; }

    /// <summary>More messages, before the one of that type.</summary>
    public Func<byte, byte[]?>? Before { get; init; }

    /// <summary>How long the pieces of the encrypted handshake are.</summary>
    public int PieceBytes { get; init; } = 16384;

    /// <summary>Asks for the hello again, with this to be given back.</summary>
    public byte[]? Cookie { get; init; }

    public byte[] Certificates { get; init; } = [0, 0, 0, 6, 0, 0, 1, 42, 0, 0];

    public ushort Scheme { get; init; } = 0x0403;

    public Func<byte[], byte[]> Sign { get; init; } = _ => [1, 2, 3];

    /// <summary>What the client sent, record by record: its type and content, and what it was encrypted with.</summary>
    public List<(byte Type, byte[] Content)> Received { get; } = [];

    /// <summary>What comes back to the hello: the server's whole flight.</summary>
    public byte[] Answer(TlsClient client)
    {
        Take(client);
        var output = new ByteQueue();
        var hello = Received[^1].Content;
        _transcript.AddRange(hello);
        if (Cookie != null)
        {
            byte[] extensions = [0, 43, 0, 2, 3, 4, .. Extension(44, [(byte)(Cookie.Length >> 8), (byte)Cookie.Length, .. Cookie])];
            var retry = Hello(hello, Convert.FromHexString("CF21AD74E59A6111BE1D8C021E65B891C2A211167ABB8C5E079E09E2C8A8339C"), extensions);
            var first = Hash();
            _transcript.Clear();
            _transcript.AddRange([254, 0, 0, (byte)first.Length, .. first, .. retry]);
            Plain(output, 22, retry);
            client.Receive(output.Bytes);
            output = new ByteQueue();
            Take(client);
            hello = Received[^1].Content;
            _transcript.AddRange(hello);
        }

        var serverHello = Message(2, Hello(hello, [.. Enumerable.Repeat((byte)7, 32)], [0, 43, 0, 2, 3, 4, .. Extension(51, [0, 0x1D, 0, 32, .. s_publicKey])])[4..]);
        Plain(output, 22, serverHello);
        Plain(output, 20, [1]);
        var share = hello.AsSpan().IndexOf((byte[])[0, 51, 0, 38, 0, 36, 0, 0x1D, 0, 32]);
        var schedule = new KeySchedule(CipherSuite.Hash(Suite));
        schedule.MixIn(X25519.Agree(s_privateKey, hello.AsSpan(share + 10, 32))!);
        _clientSecret = schedule.Derive("c hs traffic", Hash());
        var serverSecret = schedule.Derive("s hs traffic", Hash());
        _reading = new RecordKeys(Suite, [.. _clientSecret]);
        _writing = new RecordKeys(Suite, [.. serverSecret]);

        List<byte> flight = [.. Message(8, [0, 0]), .. Message(11, Certificates)];
        byte[] signed = [.. Enumerable.Repeat((byte)' ', 64), .. "TLS 1.3, server CertificateVerify\0"u8, .. Hash()];
        var signature = Sign(signed);
        flight.AddRange(Message(15, [(byte)(Scheme >> 8), (byte)Scheme, (byte)(signature.Length >> 8), (byte)signature.Length, .. signature]));
        flight.AddRange(Message(20, KeySchedule.FinishedTag(CipherSuite.Hash(Suite), serverSecret, Hash())));
        foreach (var piece in flight.Chunk(PieceBytes))
            _writing.Seal(22, piece, output);
        schedule.Advance();
        var clientData = schedule.Derive("c ap traffic", Hash());
        _writing = new RecordKeys(Suite, schedule.Derive("s ap traffic", Hash()));
        _clientData = clientData;
        return output.Bytes.ToArray();
    }

    private byte[] _clientData = [];

    /// <summary>Takes the client's end of the handshake, and checks it.</summary>
    public bool IsOpen(TlsClient client)
    {
        var from = Received.Count;
        Take(client);
        var messages = Received.Skip(from).Where(each => each.Type == 22).ToList();
        if (messages.Count == 0)
            return false;
        foreach (var each in messages.SkipLast(1))
            _transcript.AddRange(each.Content);
        var isRight = messages[^1].Content.AsSpan(4).SequenceEqual(KeySchedule.FinishedTag(CipherSuite.Hash(Suite), _clientSecret, Hash()));
        _reading = new RecordKeys(Suite, _clientData);
        return isRight;
    }

    /// <summary>A record of the server's, encrypted.</summary>
    public byte[] Seal(byte type, params byte[] content)
    {
        var output = new ByteQueue();
        _writing!.Seal(type, content, output);
        return output.Bytes.ToArray();
    }

    public void UpdateWriting() => _writing!.Update();

    public void UpdateReading() => _reading!.Update();

    /// <summary>Reads what the client has to send.</summary>
    public void Take(TlsClient client)
    {
        _incoming.Append(client.Outgoing);
        client.Sent(client.Outgoing.Length);
        while (_incoming.Count != 0)
        {
            var bytes = _incoming.Bytes;
            var length = 5 + (bytes[3] << 8 | bytes[4]);
            var record = bytes[..length].ToArray();
            _incoming.Remove(length);
            if (record[0] == 23)
            {
                if (!_reading!.TryOpen(record, out var type, out var content))
                    throw new InvalidOperationException("the client's record cannot be read");
                Received.Add((type, record[5..(5 + content)]));
            }
            else
            {
                Received.Add((record[0], record[5..]));
            }
        }
    }

    public static byte[] Extension(int type, byte[] value) => [(byte)(type >> 8), (byte)type, (byte)(value.Length >> 8), (byte)value.Length, .. value];

    public static byte[] Framed(byte type, byte[] body) => [type, (byte)(body.Length >> 16), (byte)(body.Length >> 8), (byte)body.Length, .. body];

    private byte[] Message(byte type, byte[] body)
    {
        var before = Before?.Invoke(type) ?? [];
        var message = Framed(type, body);
        if (Change != null)
            message = Change(type, message);
        _transcript.AddRange(before);
        _transcript.AddRange(message);
        return [.. before, .. message];
    }

    // Everything of a ServerHello with the client's session ID.
    private byte[] Hello(byte[] client, byte[] random, byte[] extensions) =>
        Framed(2, [3, 3, .. random, 32, .. client[39..71], (byte)(Suite >> 8), (byte)Suite, 0, (byte)(extensions.Length >> 8), (byte)extensions.Length, .. extensions]);

    private byte[] Hash() => Hashes.Hash(CipherSuite.Hash(Suite), _transcript.ToArray());

    private static void Plain(ByteQueue to, byte type, byte[] content) => to.Append([type, 3, 3, (byte)(content.Length >> 8), (byte)content.Length, .. content]);
}

/// <summary>Takes any certificate, for the tests that are about something else.</summary>
internal sealed class AnyServer : IServerProof
{
    public CertificateProblem Check(List<byte[]> certificates) => CertificateProblem.None;

    public bool Verifies(ushort scheme, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature) => true;
}
