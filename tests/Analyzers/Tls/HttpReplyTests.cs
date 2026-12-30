using System.Text;
using DotOS.Apps;
using DotOS.Fetch;
using DotOS.Interfaces;
using Xunit;

namespace DotOS.Tests.Analyzers.Tls;

/// <summary>What the shell's fetch reads (#93): addresses, and answers of HTTP in pieces of any length.</summary>
public sealed class HttpReplyTests
{
    [Theory]
    [InlineData("https://example.org/a?b=1#c", true, "example.org", 443, "/a?b=1", "example.org")]
    [InlineData("http://example.org", false, "example.org", 80, "/", "example.org")]
    [InlineData("HTTP://example.org:8080/x", false, "example.org", 8080, "/x", "example.org:8080")]
    [InlineData("example.org/x", true, "example.org", 443, "/x", "example.org")]
    [InlineData("example.org?q", true, "example.org", 443, "/?q", "example.org")]
    [InlineData("https://[2001:db8::1]:4430/x", true, "2001:db8::1", 4430, "/x", "[2001:db8::1]:4430")]
    [InlineData("https://192.0.2.1/", true, "192.0.2.1", 443, "/", "192.0.2.1")]
    [InlineData("https://example.org:443/", true, "example.org", 443, "/", "example.org")]
    public void AddressesAreRead(string text, bool isSecure, string host, int port, string path, string authority)
    {
        var address = WebAddress.Read(text)!;
        Assert.Equal((isSecure, host, (ushort)port, path, authority), (address.IsSecure, address.Host, address.Port, address.Path, address.Authority));
    }

    // What the owner is asked about (#223).
    [Theory]
    [InlineData("example.org", AppAccess.Internet)]
    [InlineData("localhost", AppAccess.Machine)]
    [InlineData("a.localhost", AppAccess.Machine)]
    [InlineData("127.0.0.2", AppAccess.Machine)]
    [InlineData("::1", AppAccess.Machine)]
    [InlineData("10.0.2.2", AppAccess.Local)]
    [InlineData("172.31.0.1", AppAccess.Local)]
    [InlineData("172.32.0.1", AppAccess.Internet)]
    [InlineData("192.168.1.1", AppAccess.Local)]
    [InlineData("169.254.1.1", AppAccess.Local)]
    [InlineData("192.0.2.1", AppAccess.Internet)]
    [InlineData("fe80::1", AppAccess.Local)]
    [InlineData("fd00::1", AppAccess.Local)]
    [InlineData("2001:db8::1", AppAccess.Internet)]
    public void OnlyWhatAnAddressNeedsIsAskedFor(string host, AppAccess expected) => Assert.Equal(expected, HostReach.Of(host));

    [Theory]
    [InlineData("")]
    [InlineData("https://")]
    [InlineData("https:///x")]
    [InlineData("https://example.org:0/")]
    [InlineData("https://example.org:99999/")]
    [InlineData("https://example.org:x/")]
    [InlineData("https://[::1/")]
    [InlineData("https://[::1]x/")]
    [InlineData("https://user:secret@example.org/")]
    [InlineData("https://example.org/a b")]
    [InlineData("https://example.org/a\r\nHost: other")]
    [InlineData("https://ex\u00E4mple.org/")]
    public void WhatIsNoAddressIsRefused(string text) => Assert.Null(WebAddress.Read(text));

    [Theory]
    [InlineData("https://example.org/a/b?c", "/x", "https example.org 443 /x")]
    [InlineData("https://example.org/a/b?c/d", "x", "https example.org 443 /a/x")]
    [InlineData("https://example.org/a", "https://other.example:4430/y#z", "https other.example 4430 /y")]
    [InlineData("https://example.org/a", "//other.example/y", "https other.example 443 /y")]
    [InlineData("http://example.org/a", "https://example.org/a", "https example.org 443 /a")]
    [InlineData("http://example.org/a", "//other.example/y", "http other.example 80 /y")]
    [InlineData("https://example.org/a", "http://example.org/a", null)]             // it would give up encryption
    [InlineData("https://example.org/a", "ftp://example.org/a", null)]
    [InlineData("https://example.org/a", "", null)]
    [InlineData("https://example.org/a", "/x y", null)]
    public void AServerCanSendOn(string from, string location, string? expected)
    {
        var next = WebAddress.Read(from)!.Follow(location);
        Assert.Equal(expected, next == null ? null : $"{(next.IsSecure ? "https" : "http")} {next.Host} {next.Port} {next.Path}");
    }

    [Theory]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 5\r\n\r\nhello", 200, "hello", false)]
    [InlineData("HTTP/1.1 200\r\ncontent-length:5\r\n\r\nhellotoo much", 200, "hello", false)]
    [InlineData("HTTP/1.0 200 OK\r\n\r\nto the end", 200, "to the end", true)]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: Chunked\r\n\r\n5\r\nhello\r\nA;x=y\r\n0123456789\r\n0\r\nMore: x\r\n\r\n", 200, "hello0123456789", false)]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n", 200, "", false)]
    [InlineData("HTTP/1.1 204 No Content\r\n\r\n", 204, "", false)]
    [InlineData("HTTP/1.1 103 Early\r\nLocation: /no\r\n\r\nHTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok", 200, "ok", false)]
    public void AnswersAreReadInPiecesOfAnyLength(string text, int code, string body, bool needsEnd)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        for (var piece = 1; piece <= bytes.Length; piece++)
        {
            var (reply, taken) = Read(bytes, piece);
            Assert.Equal(!needsEnd, reply.IsWhole);
            reply.End();
            Assert.True(reply.IsWhole);
            Assert.Equal((code, body, ""), (reply.Code, taken, reply.Location));
        }
    }

    [Theory]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 5\r\nContent-Length: 5\r\n\r\nhello")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 5\r\nTransfer-Encoding: chunked\r\n\r\nhello")]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: gzip, chunked\r\n\r\n0\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: -5\r\n\r\nhello")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length : 5\r\n\r\nhello")]
    [InlineData("HTTP/1.1 200 OK\r\nX: a\r\n b\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\nContent-Length: 5\n\nhello")]
    [InlineData("HTTP/1.1 200 OK\r\nX: a\rb\r\n\r\n")]
    [InlineData("HTTP/1.1 2000 OK\r\n\r\n")]
    [InlineData("HTTP/1.1 999 OK\r\n\r\n")]
    [InlineData("HTTP/2 200\r\n\r\n12345")]
    [InlineData("SSH-2.0-OpenSSH_9.9\r\n")]
    [InlineData("HTTP/1.1 101 Switching\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\nzz\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n1000000000000000\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n2\r\nhello\r\n")]
    public void WhatIsWrongIsRefused(string text) => Assert.True(Read(Encoding.ASCII.GetBytes(text), 7).Reply.IsWrong);

    [Fact]
    public void WhatIsCutShortIsNotWhole()
    {
        var bytes = "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n5\r\nhello\r\n0\r\n\r\n"u8.ToArray();
        for (var length = 0; length < bytes.Length; length++)
        {
            var (reply, _) = Read(bytes[..length], 100);
            Assert.False(reply.IsWhole || reply.IsWrong);
            reply.End();
            Assert.False(reply.IsWhole);
        }
    }

    [Fact]
    public void AHeadWithoutAnEndIsRefused()
    {
        var reply = new HttpReply();
        reply.Add("HTTP/1.1 200 OK\r\n"u8, _ => true);
        var line = Encoding.ASCII.GetBytes("X: " + new string('a', 1000) + "\r\n");
        var lines = 0;
        while (reply.Add(line, _ => true))
            Assert.True(++lines < 100);
        Assert.True(reply.IsWrong);
        reply = new HttpReply();
        Assert.False(reply.Add([.. Enumerable.Repeat((byte)'H', 20_000)], _ => true));
    }

    [Fact]
    public void ItStopsWhenNothingMoreIsTaken()
    {
        var reply = new HttpReply();
        Assert.False(reply.Add("HTTP/1.1 200 OK\r\nContent-Length: 5\r\n\r\nhello"u8, _ => false));
        Assert.False(reply.IsWhole || reply.IsWrong);
    }

    [Fact]
    public void DamagedAnswersAreErrorsAndNeverExceptions()
    {
        var good = "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\nLocation: /x\r\n\r\n5\r\nhello\r\nA;x=y\r\n0123456789\r\n0\r\nMore: x\r\n\r\n"u8.ToArray();
        for (var seed = 0; seed < 100_000; seed++)
        {
            var random = new Random(seed);
            var (reply, _) = Read(Damage.Any(random, good), random.Next(1, 100));
            reply.End();
            Assert.True(reply.IsWhole || reply.IsWrong);
        }
    }

    private static (HttpReply Reply, string Taken) Read(byte[] bytes, int piece)
    {
        var reply = new HttpReply();
        var taken = new StringBuilder();
        foreach (var part in bytes.Chunk(piece))
        {
            if (!reply.Add(part, each =>
            {
                taken.Append(Encoding.Latin1.GetString(each));
                return true;
            }))
                break;
        }

        return (reply, taken.ToString());
    }
}
