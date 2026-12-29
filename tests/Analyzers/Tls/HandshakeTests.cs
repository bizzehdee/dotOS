using System.Globalization;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using DotKernel.Crypto;
using DotKernel.Tests.Integration.Infrastructure;
using DotKernel.Tls;
using Xunit;
using Request = DotKernel.Tests.Analyzers.Tls.TestAuthority.Request;

namespace DotKernel.Tests.Analyzers.Tls;

/// <summary>The client of TLS 1.3 (#93): against recorded handshakes, against .NET's server, and against one that misbehaves.</summary>
public sealed partial class HandshakeTests
{
    private const string Host = "www.example.org";
    private static readonly byte[] s_privateKey = [.. Enumerable.Range(100, 32).Select(i => (byte)i)];
    private static readonly long s_now = TestAuthority.Now.ToUnixTimeSeconds();

    [Theory]
    [InlineData("3.  Simple 1-RTT Handshake", "4.  Resumed 0-RTT Handshake")]
    [InlineData("7.  Compatibility Mode", "8.  Security Considerations")]
    public void TheRecordedHandshakesComeOutByteForByte(string from, string to)
    {
        var text = File.ReadAllText(Path.Combine(RepositoryLayout.RepositoryRoot, "research/sources/rfc-internet/rfc8448.txt"));
        text = PageBreak().Replace(text, "\n");
        var section = text[text.LastIndexOf("\n" + from, StringComparison.Ordinal)..text.LastIndexOf("\n" + to, StringComparison.Ordinal)];
        var privateKey = Hex(Regex.Match(section, @"\{client\}  create an ephemeral x25519 key pair:\s+private key \(32 octets\):([0-9a-f\s]+)").Groups[1].Value);
        var hello = Hex(Regex.Match(section, @"ClientHello \(\d+ octets\):([0-9a-f\s]+)").Groups[1].Value);
        var records = Regex.Matches(section, @"\{(client|server)\}  send ([a-z_]+) record:(?:(?!\{(?:client|server)\}).)*?complete record \(\d+ octets\):([0-9a-f\s]+)", RegexOptions.Singleline)
            .Select(match => (Who: match.Groups[1].Value, Kind: match.Groups[2].Value, Bytes: Hex(match.Groups[3].Value))).ToList();
        Assert.True(records.Count >= 6);
        var data = Enumerable.Range(0, 50).Select(i => (byte)i).ToArray();

        var client = TlsClient.Replay(hello, hello[39..(39 + hello[38])], privateKey, new AnyServer());
        var sent = 0;
        var wasRead = false;
        foreach (var (who, kind, bytes) in records)
        {
            if (who == "server")
            {
                client.Receive(bytes);
                Assert.NotEqual(TlsState.Failed, client.State);
                if (kind == "application_data")
                {
                    var read = new byte[100];
                    Assert.Equal(50, client.Read(read));
                    Assert.Equal(data, read[..50]);
                    wasRead = true;
                }

                continue;
            }

            if (kind == "application_data")
                Assert.True(client.Write(data));
            else if (kind == "alert")
                client.Finish();
            Assert.Equal(bytes, client.Outgoing[..bytes.Length].ToArray());
            client.Sent(bytes.Length);
            sent++;
        }

        Assert.Equal(0, client.Outgoing.Length);
        Assert.True(client.HasEnded);
        Assert.Equal(from[0] == '3', wasRead);
        Assert.True(sent >= 4);
    }

    [Theory]
    [InlineData(TlsCipherSuite.TLS_CHACHA20_POLY1305_SHA256, "P256")]
    [InlineData(TlsCipherSuite.TLS_AES_128_GCM_SHA256, "RSA")]
    [InlineData(TlsCipherSuite.TLS_AES_256_GCM_SHA384, "P384")]
    public async Task DotNetsServerTalksWithIt(TlsCipherSuite suite, string key)
    {
        using var root = TestAuthority.Root();
        using var server = Server(root, key == "RSA" ? RSA.Create(2048) : ECDsa.Create(key == "P256" ? ECCurve.NamedCurves.nistP256 : ECCurve.NamedCurves.nistP384));
        var client = Client(root, Host, "h9", "http/1.1");
        await using var wire = new Wire(client);
        await using var stream = new SslStream(wire);
        string? asked = null;
#pragma warning disable CA1416 // The tests run where OpenSSL is.
        var options = new SslServerAuthenticationOptions
        {
            ServerCertificateSelectionCallback = (_, name) =>
            {
                asked = name;
                return WithKey(server);
            },
            EnabledSslProtocols = SslProtocols.Tls13,
            CipherSuitesPolicy = new CipherSuitesPolicy([suite]),
            ApplicationProtocols = [SslApplicationProtocol.Http11],
            ClientCertificateRequired = key == "RSA",       // it has none, and says so
            RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate == null,
        };
#pragma warning restore CA1416
        await stream.AuthenticateAsServerAsync(options, TestContext.Current.CancellationToken);
        Assert.Equal(suite, stream.NegotiatedCipherSuite);
        Assert.Equal(TlsState.Open, client.State);
        Assert.Equal("http/1.1", client.Protocol);
        Assert.Equal(Host, asked);

        // Both ways, more than a record.
        var random = new Random(1);
        foreach (var length in new[] { 1, 16384, 16385, 100_000 })
        {
            var data = new byte[length];
            random.NextBytes(data);
            Assert.True(client.Write(data));
            var back = new byte[length];
            await stream.ReadExactlyAsync(back, TestContext.Current.CancellationToken);
            Assert.Equal(data, back);
            await stream.WriteAsync(data, TestContext.Current.CancellationToken);
            var read = new byte[length];
            for (var at = 0; at < length;)
            {
                var count = client.Read(read.AsSpan(at));
                Assert.NotEqual(0, count);
                at += count;
            }

            Assert.Equal(data, read);
        }

        client.Finish();
        Assert.False(client.Write([1]));
        Assert.Equal(0, await stream.ReadAsync(new byte[1], TestContext.Current.CancellationToken));
        Assert.False(client.HasEnded);
        await stream.ShutdownAsync();
        Assert.True(client.HasEnded);
        client.ReceiveEnd();
        Assert.Equal(TlsProblem.None, client.Problem);
    }

    [Fact]
    public async Task AServerThatIsSomebodyElseIsRefused()
    {
        using var root = TestAuthority.Root();
        using var other = TestAuthority.Root();
        using var server = Server(root, ECDsa.Create(ECCurve.NamedCurves.nistP256));
        foreach (var (client, problem) in new[]
        {
            (Client(root, "www.example.net"), CertificateProblem.WrongName),
            (Client(other, Host), CertificateProblem.BadSignature),
            (TlsClient.Create(ServerName.FromName(Host)!, new RootList(), s_now)!, CertificateProblem.NotTrusted),
            (TlsClient.Create(ServerName.FromName(Host)!, Roots(root), 0)!, CertificateProblem.NoClock),
        })
        {
            await using var wire = new Wire(client);
            await using var stream = new SslStream(wire);
            await Assert.ThrowsAnyAsync<Exception>(() => stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = WithKey(server), EnabledSslProtocols = SslProtocols.Tls13 },
                TestContext.Current.CancellationToken));
            Assert.Equal((TlsState.Failed, TlsProblem.Certificate, problem), (client.State, client.Problem, client.CertificateProblem));
            Assert.False(client.Write([1]));
        }
    }

    [Fact]
    public async Task AnOlderServerIsRefused()
    {
        using var root = TestAuthority.Root();
        using var server = Server(root, ECDsa.Create(ECCurve.NamedCurves.nistP256));
        var client = Client(root, Host);
        await using var wire = new Wire(client);
        await using var stream = new SslStream(wire);
        await Assert.ThrowsAnyAsync<Exception>(() => stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = WithKey(server), EnabledSslProtocols = SslProtocols.Tls12 },
            TestContext.Current.CancellationToken));
        Assert.Equal((TlsState.Failed, TlsProblem.OldVersion), (client.State, client.Problem));
    }

    [Fact]
    public void AnOlderServersHelloIsRefused()
    {
        foreach (var extensions in new byte[][] { [], [0, 5, 0xFF, 1, 0, 1, 0] })
        {
            var client = Client();
            client.Receive([22, 3, 3, 0, (byte)(42 + extensions.Length), .. PlayedServer.Framed(2, [3, 3, .. new byte[32], 0, 0xC0, 0x2F, 0, .. extensions])]);
            Assert.Equal((TlsProblem.OldVersion, (byte)70), (client.Problem, client.Alert));
        }
    }

    [Theory]
    [InlineData(CipherSuite.ChaCha20Poly1305, 16384)]
    [InlineData(CipherSuite.Aes256Gcm, 1)]
    [InlineData(CipherSuite.Aes128Gcm, 7)]
    public void PiecesOfAnyLengthWork(int suite, int pieceBytes)
    {
        var client = Client();
        var server = new PlayedServer { Suite = (ushort)suite, PieceBytes = pieceBytes, Certificates = [0, 0, 4, 5, 0, 4, 0, .. new byte[1024], 0, 0] };
        foreach (var each in server.Answer(client))
            client.Receive([each]);
        Assert.Equal(TlsState.Open, client.State);
        Assert.True(server.IsOpen(client));
        Assert.Contains(server.Received, each => each.Type == 20);
    }

    [Fact]
    public void ACookieIsGivenBack()
    {
        var client = Client();
        byte[] cookie = [.. Enumerable.Range(0, 300).Select(i => (byte)i)];
        var server = new PlayedServer { Cookie = cookie };
        client.Receive(server.Answer(client));
        Assert.Equal(TlsState.Open, client.State);
        Assert.True(server.IsOpen(client));
        var hellos = server.Received.Where(each => each.Type == 22 && each.Content[0] == 1).Select(each => each.Content).ToList();
        Assert.Equal(2, hellos.Count);
        // But for the cookie they are the same.
        byte[] extension = PlayedServer.Extension(44, [1, 44, .. cookie]);
        var at = hellos[1].AsSpan().IndexOf(extension);
        Assert.True(at > 0);
        byte[] without = [.. hellos[1][..at], .. hellos[1][(at + extension.Length)..]];
        Assert.Equal(hellos[0][71..^0].Length, without[71..].Length);
        Assert.Equal(hellos[0][^40..], without[^40..]);
        Assert.Single(server.Received, each => each.Type == 20);
    }

    [Fact]
    public void ASecondRetryAndOneWithoutAReasonAreRefused()
    {
        byte[] Retry(TlsClient client, byte[] extensions)
        {
            var hello = client.Outgoing[5..].ToArray();
            return [22, 3, 3, 0, (byte)(4 + 72 + extensions.Length), .. PlayedServer.Framed(2, [3, 3, .. Convert.FromHexString("CF21AD74E59A6111BE1D8C021E65B891C2A211167ABB8C5E079E09E2C8A8339C"), 32,
                .. hello[39..71], 0x13, 3, 0, 0, (byte)extensions.Length, .. extensions])];
        }

        byte[] version = [0, 43, 0, 2, 3, 4];
        byte[] cookie = PlayedServer.Extension(44, [0, 1, 9]);
        foreach (byte[] extensions in new byte[][] { version, [.. version, 0, 51, 0, 2, 0, 0x1D], [.. version, 0, 51, 0, 2, 0, 0x17], [.. version, .. PlayedServer.Extension(44, [0, 0])] })
        {
            var client = Client();
            client.Receive(Retry(client, extensions));
            Assert.Equal(TlsProblem.Protocol, client.Problem);
        }

        var twice = Client();
        var retry = Retry(twice, [.. version, .. cookie]);
        twice.Receive(retry);
        Assert.Equal(TlsState.Connecting, twice.State);
        twice.Receive(retry);
        Assert.Equal(TlsProblem.Protocol, twice.Problem);
    }

    [Fact]
    public void KeysChangeWhenTheServerWants()
    {
        var (client, server) = Open();
        for (var round = 0; round < 40; round++)
        {
            client.Receive(server.Seal(22, 24, 0, 0, 1, (byte)(round % 2)));
            server.UpdateWriting();
            client.Receive(server.Seal(23, (byte)round));
            var read = new byte[9];
            Assert.Equal(1, client.Read(read));
            Assert.Equal(round, read[0]);
            server.Received.Clear();
            server.Take(client);
            if (round % 2 == 0)
            {
                Assert.Empty(server.Received);
            }
            else
            {
                Assert.Equal([24, 0, 0, 1, 0], Assert.Single(server.Received).Content);
                server.UpdateReading();
            }

            Assert.True(client.Write([1, 2, 3]));
            server.Take(client);
            Assert.Equal([1, 2, 3], server.Received[^1].Content);
        }
    }

    [Fact]
    public void OneThatOnlyChangesKeysIsRefused()
    {
        var (client, server) = Open();
        for (var i = 0; i < 33; i++)
        {
            Assert.Equal(TlsState.Open, client.State);
            client.Receive(server.Seal(22, 24, 0, 0, 1, 1));
            server.UpdateWriting();
        }

        Assert.Equal(TlsProblem.Protocol, client.Problem);
    }

    [Fact]
    public void WhatIsCutShortIsNotTakenForTheEnd()
    {
        var (client, server) = Open();
        client.Receive(server.Seal(23, 1, 2, 3));
        client.ReceiveEnd();
        Assert.Equal((TlsState.Failed, TlsProblem.CutShort), (client.State, client.Problem));
        Assert.Equal(3, client.Read(new byte[10]));         // that much was the server's

        (client, server) = Open();
        client.Receive(server.Seal(21, 1, 0));
        client.ReceiveEnd();
        Assert.Equal((TlsState.Open, TlsProblem.None), (client.State, client.Problem));

        var connecting = Client();
        connecting.ReceiveEnd();
        Assert.Equal(TlsProblem.CutShort, connecting.Problem);
    }

    [Fact]
    public void ReplayedMovedAndChangedRecordsAreRefused()
    {
        var (client, server) = Open();
        var record = server.Seal(23, 1, 2, 3);
        client.Receive(record);
        client.Receive(record);
        Assert.Equal((TlsProblem.Damaged, (byte)20), (client.Problem, client.Alert));
        server.Received.Clear();
        server.Take(client);
        Assert.Equal([2, 20], Assert.Single(server.Received).Content);
        Assert.Equal(3, client.Read(new byte[10]));

        (client, server) = Open();
        _ = server.Seal(23, 1);
        client.Receive(server.Seal(23, 2));
        Assert.Equal(TlsProblem.Damaged, client.Problem);

        for (var bit = 0; bit < record.Length * 8; bit++)
        {
            (client, server) = Open();
            record = server.Seal(23, 1, 2, 3);
            record[bit / 8] ^= (byte)(1 << (bit % 8));
            client.Receive([.. record, .. new byte[70_000]]);
            Assert.Equal(TlsState.Failed, client.State);
            Assert.Equal(0, client.Available);
        }
    }

    [Fact]
    public void PaddingIsTakenOffAndTooMuchIsRefused()
    {
        var (client, server) = Open();
        client.Receive(server.Seal(0, 5, 6, 7, 23, 0, 0, 0));       // the content type is the last that is not zero
        var read = new byte[9];
        Assert.Equal(3, client.Read(read));
        Assert.Equal([5, 6, 7], read[..3]);
        client.Receive(server.Seal(23));
        Assert.Equal(TlsState.Open, client.State);
        client.Receive(server.Seal(23, new byte[16384]));
        Assert.Equal(16384, client.Available);
        client.Receive(server.Seal(23, new byte[16385]));
        Assert.Equal((TlsProblem.Protocol, (byte)22), (client.Problem, client.Alert));

        (client, server) = Open();
        client.Receive(server.Seal(0, 0, 0));
        Assert.Equal(TlsProblem.Protocol, client.Problem);
    }

    [Fact]
    public void WhatDoesNotBelongThereIsRefused()
    {
        foreach (var (type, content) in new (byte, byte[])[]
        {
            (22, [1, 0, 0, 0]), (22, [20, 0, 0, 0]), (22, [24, 0, 0, 1, 2]), (22, [24, 0, 0, 0]), (22, [24, 0, 0, 2, 0, 0]), (22, []), (22, [4, 2, 0, 1]), (21, []), (21, [1]), (21, [2, 40, 0]), (20, [1]), (24, [1]),
        })
        {
            var (client, server) = Open();
            client.Receive(server.Seal(type, content));
            Assert.Equal(TlsProblem.Protocol, client.Problem);
        }

        // Something else between two parts of a message, and one that goes on past a change of keys.
        foreach (var second in new Func<PlayedServer, byte[]>[] { server => server.Seal(23, 1), server => server.Seal(21, 1, 0) })
        {
            var (client, server) = Open();
            client.Receive(server.Seal(22, 4, 0, 0));
            client.Receive(second(server));
            Assert.Equal(TlsProblem.Protocol, client.Problem);
        }

        var (last, by) = Open();
        last.Receive(by.Seal(22, 24, 0, 0, 1, 0, 4, 0, 0, 0));
        Assert.Equal(TlsProblem.Protocol, last.Problem);

        // Without encryption nothing counts any more.
        foreach (byte[] plain in new byte[][] { [21, 3, 3, 0, 2, 1, 0], [23, 3, 3, 0, 1, 1], [20, 3, 3, 0, 1, 1], [22, 3, 3, 0, 4, 4, 0, 0, 0], [99, 3, 3, 0, 0] })
        {
            var (client, _) = Open();
            client.Receive(plain);
            Assert.Equal(TlsState.Failed, client.State);
            Assert.False(client.HasEnded);
        }
    }

    [Fact]
    public void AnAlertSaysWhy()
    {
        var client = Client();
        client.Receive([21, 3, 3, 0, 2, 2, 40]);
        Assert.Equal((TlsProblem.Refused, (byte)40), (client.Problem, client.Alert));
        client = Client();
        client.Receive([21, 3, 3, 0, 2, 2, 70]);
        Assert.Equal(TlsProblem.OldVersion, client.Problem);
        client = Client();
        client.Receive([21, 3, 3, 0, 2, 1, 0]);
        Assert.Equal((TlsState.Failed, TlsProblem.Refused), (client.State, client.Problem));
        var (open, server) = Open();
        open.Receive(server.Seal(21, 1, 90));
        Assert.Equal(TlsState.Open, open.State);
    }

    public static TheoryData<string> Mistakes => [.. s_mistakes.Keys];

    private static readonly Dictionary<string, (PlayedServer Server, byte Alert)> s_mistakes = new()
    {
        ["another session ID"] = (Changing(2, message => With(message, 4 + 2 + 32 + 1, 0xEE)), 47),
        ["a suite that was not offered"] = (Changing(2, message => With(message, 4 + 2 + 32 + 33 + 1, 4)), 47),
        ["compression"] = (Changing(2, message => With(message, 4 + 2 + 32 + 33 + 2, 1)), 47),
        ["version 1.4"] = (Changing(2, message => With(message, 4 + 2 + 32 + 33 + 2 + 1 + 2 + 5, 5)), 47),
        ["another group"] = (Changing(2, message => With(message, 4 + 2 + 32 + 33 + 2 + 1 + 2 + 6 + 5, 0x1E)), 47),
        ["a key of zeros"] = (Changing(2, message => [.. message[..^32], .. new byte[32]]), 47),
        ["no key"] = (Changing(2, message => Shorter(message, 40)), 109),
        ["an extension twice"] = (Changing(8, _ => PlayedServer.Framed(8, [0, 8, 0, 10, 0, 0, 0, 10, 0, 0])), 47),
        ["an extension that was not asked for"] = (Changing(8, _ => PlayedServer.Framed(8, [0, 4, 0x12, 0x34, 0, 0])), 110),
        ["a protocol that was not offered"] = (Changing(8, _ => PlayedServer.Framed(8, [0, 9, 0, 16, 0, 5, 0, 3, 2, (byte)'h', (byte)'2'])), 47),
        ["two protocols"] = (Changing(8, _ => PlayedServer.Framed(8, [0, 10, 0, 16, 0, 6, 0, 4, 1, (byte)'a', 1, (byte)'b'])), 50),
        ["no certificate"] = (Changing(11, _ => PlayedServer.Framed(11, [0, 0, 0, 0])), 50),
        ["a certificate with an extension"] = (Changing(11, _ => PlayedServer.Framed(11, [0, 0, 0, 10, 0, 0, 1, 42, 0, 4, 0, 5, 0, 0])), 110),
        ["a context"] = (Changing(11, _ => PlayedServer.Framed(11, [1, 9, 0, 0, 6, 0, 0, 1, 42, 0, 0])), 50),
        ["a signature as in 1.2"] = (Changing(15, message => With(message, 5, 1)), 47),
        ["a signature with SHA-1"] = (Changing(15, message => With(With(message, 4, 2), 5, 3)), 47),
        ["a wrong Finished"] = (Changing(20, message => With(message, 10, 0)), 51),
        ["a Finished that is too short"] = (Changing(20, message => Shorter(message, 1, false)), 51),
        ["the certificate left out"] = (Changing(11, _ => []), 10),
        ["the signature left out"] = (Changing(15, _ => []), 10),
        ["another hello"] = (new PlayedServer { Before = type => type == 8 ? PlayedServer.Framed(2, new byte[40]) : null }, 10),
        ["a ticket too early"] = (new PlayedServer { Before = type => type == 20 ? PlayedServer.Framed(4, new byte[40]) : null }, 10),
        ["new keys too early"] = (new PlayedServer { Before = type => type == 20 ? PlayedServer.Framed(24, [0]) : null }, 10),
        ["two requests for a certificate"] = (new PlayedServer { Before = type => type == 11 ? [.. PlayedServer.Framed(13, [0, 0, 0]), .. PlayedServer.Framed(13, [0, 0, 0])] : null }, 10),
        ["a request after the certificate"] = (new PlayedServer { Before = type => type == 15 ? PlayedServer.Framed(13, [0, 0, 0]) : null }, 10),
        ["a message that is too long"] = (Changing(11, _ => [11, 2, 0, 1]), 50),
    };

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void AMistakeOfTheServersIsToldToIt(string mistake)
    {
        var (server, alert) = s_mistakes[mistake];
        var client = Client();
        client.Receive(server.Answer(client));
        Assert.Equal((TlsState.Failed, alert), (client.State, client.Alert));
        Assert.Contains(client.Problem, new[] { TlsProblem.Protocol, TlsProblem.Damaged });
        // The last thing that goes out is the alert, in the clear or not.
        Assert.False(client.Outgoing.IsEmpty);
        Assert.Equal(0, client.Available);
        client.Receive(new byte[100]);
        Assert.Equal(alert, client.Alert);
    }

    [Fact]
    public void ARequestForACertificateGetsNone()
    {
        var client = Client();
        var server = new PlayedServer { Before = type => type == 11 ? PlayedServer.Framed(13, [0, 0, 8, 0, 13, 0, 4, 0, 2, 4, 3]) : null };
        client.Receive(server.Answer(client));
        Assert.True(server.IsOpen(client));
        Assert.Contains(server.Received, each => each.Type == 22 && each.Content.AsSpan().SequenceEqual((byte[])[11, 0, 0, 4, 0, 0, 0, 0]));
    }

    [Fact]
    public void TheServerHasToSignTheHandshake()
    {
        using var root = TestAuthority.Root();
        using var server = Server(root, ECDsa.Create(ECCurve.NamedCurves.nistP256));
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] list = [0, 0, (byte)((server.Encoded.Length + 5) >> 8), (byte)(server.Encoded.Length + 5), 0, (byte)(server.Encoded.Length >> 8), (byte)server.Encoded.Length, .. server.Encoded, 0, 0];
        foreach (var (key, scheme, hash, isRight) in new[]
        {
            ((ECDsa)server.Key, (ushort)0x0403, HashAlgorithmName.SHA256, true), (other, (ushort)0x0403, HashAlgorithmName.SHA256, false),
            ((ECDsa)server.Key, (ushort)0x0503, HashAlgorithmName.SHA384, false),       // that is for the other curve
            ((ECDsa)server.Key, (ushort)0x0804, HashAlgorithmName.SHA256, false),
        })
        {
            var client = Client(root, Host);
            var played = new PlayedServer { Certificates = list, Scheme = scheme, Sign = data => key.SignData(data, hash, DSASignatureFormat.Rfc3279DerSequence) };
            client.Receive(played.Answer(client));
            Assert.Equal(isRight ? TlsState.Open : TlsState.Failed, client.State);
            Assert.Equal(isRight ? TlsProblem.None : TlsProblem.Damaged, client.Problem);
        }
    }

    [Fact]
    public void EveryHelloIsAnother()
    {
        using var root = TestAuthority.Root();
        var first = Client(root, Host).Outgoing.ToArray();
        var second = Client(root, Host).Outgoing.ToArray();
        Assert.Equal(first.Length, second.Length);
        foreach (var (from, length) in new[] { (11, 32), (44, 32), (first.Length - 32, 32) })
            Assert.True(first.AsSpan(from, length).ToArray().Zip(second.AsSpan(from, length).ToArray()).Count(pair => pair.First == pair.Second) < 8);
        Assert.Null(TlsClient.Create(ServerName.FromName(Host)!, new RootList(), s_now, ""));
        Assert.Null(TlsClient.Create(ServerName.FromName(Host)!, new RootList(), s_now, new string('a', 256)));
        // An address is not named.
        Assert.True(TlsClient.Create(ServerName.FromAddress([192, 0, 2, 1])!, new RootList(), s_now)!.Outgoing.Length < first.Length);
    }

    [Fact]
    public void DamagedHandshakesAreErrorsAndNeverExceptions()
    {
        byte[] types = [2, 8, 11, 15, 20];
        var opened = 0;
        Parallel.For(0, 100_000, new ParallelOptions { MaxDegreeOfParallelism = 8 }, seed =>
        {
            var random = new Random(seed);
            var client = Client();
            var spoilt = types[random.Next(types.Length)];
            var server = new PlayedServer
            {
                PieceBytes = random.Next(1, 200), Suite = seed % 2 == 0 ? CipherSuite.ChaCha20Poly1305 : CipherSuite.Aes128Gcm,
                Change = (type, message) => type == spoilt ? Damage.Any(random, message) : message,
            };
            var answer = server.Answer(client);
            if (seed % 4 == 0)
                answer = Damage.Any(random, answer);        // the records too
            client.Receive(answer);
            if (client.State == TlsState.Open)
                Interlocked.Increment(ref opened);          // a random number or a signature that nobody looks at here
            client.ReceiveEnd();
            Assert.Equal(TlsState.Failed, client.State);
        });
        Assert.InRange(opened, 1, 60_000);
    }

    private static PlayedServer Changing(byte type, Func<byte[], byte[]> change) => new() { Change = (each, message) => each == type ? change(message) : message };

    private static byte[] With(byte[] message, int at, byte value)
    {
        message[at] = value;
        return message;
    }

    // With the lengths of the message and, for the hello, of its extensions put right.
    private static byte[] Shorter(byte[] message, int bytes, bool hasExtensions = true)
    {
        message = message[..^bytes];
        message[3] -= (byte)bytes;
        if (hasExtensions)
            message[4 + 2 + 32 + 33 + 2 + 1 + 1] -= (byte)bytes;
        return message;
    }

    private static TlsClient Client()
    {
        var hello = new ClientHello(new byte[32], [.. Enumerable.Range(50, 32).Select(i => (byte)i)], X25519.PublicKey(s_privateKey)!, Host, ["http/1.1"]);
        return TlsClient.Create(hello, [.. s_privateKey], new AnyServer(), true, ["http/1.1"]);
    }

    private static TlsClient Client(TestAuthority root, string host, params string[] protocols) => TlsClient.Create(ServerName.FromName(host)!, Roots(root), s_now, protocols)!;

    private static (TlsClient, PlayedServer) Open()
    {
        var client = Client();
        var server = new PlayedServer();
        client.Receive(server.Answer(client));
        Assert.Equal(TlsState.Open, client.State);
        Assert.True(server.IsOpen(client));
        return (client, server);
    }

    private static RootList Roots(TestAuthority root)
    {
        var roots = new RootList();
        Assert.True(roots.Add(root.Encoded));
        return roots;
    }

    private static TestAuthority Server(TestAuthority root, AsymmetricAlgorithm key) =>
        new Request("CN=x") { Key = key, Names = [Host], Usage = X509KeyUsageFlags.DigitalSignature }.Sign(root);

    private static X509Certificate2 WithKey(TestAuthority server) =>
        server.Key is RSA rsa ? server.Certificate.CopyWithPrivateKey(rsa) : server.Certificate.CopyWithPrivateKey((ECDsa)server.Key);

    private static byte[] Hex(string text) => Convert.FromHexString(string.Concat(text.Where(char.IsAsciiHexDigit)));

    // The foot of a page, the head of the next, and the empty lines around them.
    [GeneratedRegex(@"\n+Thomson +Informational +\[Page \d+\]\n\f?\n?RFC 8448 +TLS 1\.3 Traces +January 2019\n+")]
    private static partial Regex PageBreak();

    /// <summary>The client's bytes as the stream that a server has.</summary>
    private sealed class Wire(TlsClient client) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var length = Math.Min(count, client.Outgoing.Length);
            client.Outgoing[..length].CopyTo(buffer.AsSpan(offset));
            client.Sent(length);
            return length;
        }

        public override void Write(byte[] buffer, int offset, int count) => client.Receive(buffer.AsSpan(offset, count));

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
