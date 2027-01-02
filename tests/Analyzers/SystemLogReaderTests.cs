using System.Text;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Tools.Dk;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary><c>dk logs</c> (#207) against the Debug subsystem's own protocol code over a made-up log.</summary>
public sealed class SystemLogReaderTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);
    private static readonly LogFilter Everything = new(null, 0);
    private readonly List<string> _said = [];
    private readonly List<SystemEvent> _shown = [];

    [Fact]
    public async Task EveryEventComesOnceAndInOrder()
    {
        var app = Logging(3000);
        Assert.Equal("", await ReadAsync(app, Everything));
        Assert.Equal(app.Events.Select((each, i) => new SystemEvent((ulong)i, each.Time, (int)each.Level, each.Component, each.Message)), _shown);
        Assert.Empty(_said);
    }

    /// <summary>A piece that came damaged is asked for again, and one may come a few bytes at a time.</summary>
    [Fact]
    public async Task ABadLineLosesAndDoublesNothing()
    {
        var app = Logging(1000);
        using var machine = new DkDebugTests.Machine(app, "x64");
        using var client = await machine.ConnectAsync();
        var bad = new BadLine(client.GetStream());
        Assert.Equal("", await SystemLogReader.ReadAsync(new DebugLine(bad, Patience), Everything, follow: false, _shown.Add, _said.Add, TestContext.Current.CancellationToken));
        Assert.Equal(app.Events.Select(each => each.Message), _shown.Select(each => each.Message));
        Assert.True(bad.Damaged > 10, $"{bad.Damaged}");
    }

    [Fact]
    public async Task AMessageStaysWhatItIs()
    {
        var app = Logging(0);
        string[] messages = ["", "a|b||", "two\nlines\r\n", "back\\slash \\n", new('x', 1024), new('\n', 1024), "\u001b[2J and \u00e9"];
        foreach (var message in messages)
            app.Events.Add(("app.x", LogLevel.Info, 5, message));
        Assert.Equal("", await ReadAsync(app, Everything));
        Assert.Equal([.. messages[..^1], "?[2J and ?"], _shown.Select(each => each.Message));
    }

    [Theory]
    [InlineData(null, 2, "app.hello/warning app.hello.more/error audit/audit driver.nvme/crash")]
    [InlineData("app", 0, "app.hello/debug app.hello/warning app.hello.more/error")]
    [InlineData("app.hello", 0, "app.hello/debug app.hello/warning app.hello.more/error")]
    [InlineData("app.hell", 0, "")]
    [InlineData("driver", 5, "driver.nvme/crash")]
    [InlineData("audit", 0, "audit/audit")]
    public async Task OnlyWhatWasAskedForIsShown(string? component, int level, string expected)
    {
        var app = Logging(0);
        foreach (var (from, how) in new[] { ("app.hello", LogLevel.Debug), ("system.time", LogLevel.Info), ("app.hello", LogLevel.Warning), ("app.hello.more", LogLevel.Error), ("audit", LogLevel.Audit), ("driver.nvme", LogLevel.Crash) })
            app.Events.Add((from, how, 1, "m"));
        Assert.Equal("", await ReadAsync(app, new LogFilter(component, level)));
        Assert.Equal(expected, string.Join(' ', _shown.Select(each => each.Component + "/" + SystemEvent.Levels[each.Level])));
    }

    [Fact]
    public async Task WhatComesLaterIsFollowedAndWhatWasDroppedIsCounted()
    {
        var app = Logging(10);
        app.Dropped = 100;
        using var machine = new DkDebugTests.Machine(app, "x64");
        using var client = await machine.ConnectAsync();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var following = SystemLogReader.ReadAsync(new DebugLine(client.GetStream(), Patience), Everything, follow: true, each =>
        {
            lock (_shown)
                _shown.Add(each);
        }, _said.Add, stop.Token);
        await SeeAsync(10);
        lock (app.Events)
            app.Events.Add(("app.x", LogLevel.Info, 9, "later"));
        await SeeAsync(11);
        // Faster than it is read: what it has not seen is gone.
        lock (app.Events)
        {
            app.Dropped += 50 + app.Events.Count;
            app.Events.Clear();
            app.Events.Add(("app.x", LogLevel.Info, 10, "much later"));
        }

        await SeeAsync(12);
        await stop.CancelAsync();
        Assert.Equal("", await following);
        Assert.Equal(("much later", 161UL), (_shown[^1].Message, _shown[^1].Number));
        Assert.Equal(["100 events from before are only in /System/Logs of the machine", "50 events were dropped before they could be read"], _said);

        async Task SeeAsync(int count)
        {
            for (var i = 0; i < 100; i++)
            {
                lock (_shown)
                {
                    if (_shown.Count == count)
                        return;
                }

                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            Assert.Fail($"{_shown.Count} events, not {count}");
        }
    }

    [Fact]
    public async Task NothingIsReadWithoutAYes()
    {
        var app = Logging(5);
        app.Answer = Status.MissingRights;
        Assert.Contains("did not allow", await ReadAsync(app, Everything), StringComparison.Ordinal);
        Assert.Empty(_shown);

        // Also for one that does not ask first.
        using var machine = new DkDebugTests.Machine(app, "x64");
        using var client = await machine.ConnectAsync();
        Assert.Equal("E02", await new DebugLine(client.GetStream(), Patience).AskAsync("qDotOS.Log:0,0", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("qDotOS.Log:")]
    [InlineData("qDotOS.Log:0")]
    [InlineData("qDotOS.Log:0,")]
    [InlineData("qDotOS.Log:,0")]
    [InlineData("qDotOS.Log:0,0,0")]
    [InlineData("qDotOS.Log:x,0")]
    [InlineData("qDotOS.Log:11112222333344445,0")]
    public async Task AQuestionOfAnotherFormIsRefused(string packet)
    {
        using var machine = new DkDebugTests.Machine(Logging(5), "x64");
        using var client = await machine.ConnectAsync();
        Assert.Equal("E01", await new DebugLine(client.GetStream(), Patience).AskAsync(packet, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task APlaceBeyondAnEventsEndGoesOnWithTheNext()
    {
        using var machine = new DkDebugTests.Machine(Logging(2), "x64");
        using var client = await machine.ConnectAsync();
        var answer = await new DebugLine(client.GetStream(), Patience).AskAsync("qDotOS.Log:0,ffffffffffffffff", TestContext.Current.CancellationToken);
        Assert.Equal("2,0", answer!.Split(';')[0]);
    }

    /// <summary>What the machine says is not trusted.</summary>
    [Fact]
    public async Task NonsenseFromTheMachineEndsInAMessage()
    {
        var random = new Random(207);
        foreach (var piece in (string[])["1,0;", "1,0;zz", "1,0", ";", "1,0;" + Hex("text\n"), "1,0;" + Hex("1|2|9|app.x|m\n"), "1,0;" + Hex("1|2|1||m\n"), "E01"])
        {
            var said = Packet("PacketSize=800") + Packet("O" + Hex("developer mode is on\n")) + Packet("OK") + Packet(piece);
            var problem = await SystemLogReader.ReadAsync(new DebugLine(new DkDebugTests.Babble(Encoding.ASCII.GetBytes(said)), Patience), Everything, follow: false, _shown.Add, _said.Add, TestContext.Current.CancellationToken);
            Assert.True(piece == "1,0;" ? problem.Length == 0 : problem.Contains("no log", StringComparison.Ordinal), $"{piece}: {problem}");
        }

        for (var round = 0; round < 200; round++)
        {
            var bytes = new byte[random.Next(1, 400)];
            for (var i = 0; i < bytes.Length; i++)
                bytes[i] = random.Next(4) == 0 ? (byte)"$#+OTl"[random.Next(6)] : (byte)random.Next(256);
            Assert.NotEqual("", await SystemLogReader.ReadAsync(new DebugLine(new DkDebugTests.Babble(bytes), Patience), Everything, follow: false, _shown.Add, _said.Add, TestContext.Current.CancellationToken));
        }

        Assert.Empty(_shown);
    }

    [Fact]
    public void AnEventIsPrintedWithoutWhatATerminalWouldActOn() => Assert.Equal("[   12.345678] warning app.?x: a?b\n    second",
        new SystemEvent(1, 12_345_678_999, 2, "app.\u0007x", "a\u0008b\nsecond").ToString());

    [Fact]
    public void TheCommandIsParsed()
    {
        Assert.True(DkCommandLine.TryParse(["logs"], out var command, out _));
        Assert.Equal((4446, false, Everything), (command!.DebugPort, command.Follow, command.Filter));
        Assert.True(DkCommandLine.TryParse(["logs", "--follow", "--component", "app.x", "--level", "warning", "--port", "5"], out command, out _));
        Assert.Equal((5, true, new LogFilter("app.x", 2)), (command!.DebugPort, command.Follow, command.Filter));
        foreach (var refused in (string[][])[["logs", "--level", "loud"], ["logs", "x"], ["logs", "--arch", "x64"], ["logs", "--start"], ["deploy", "p", "--follow"], ["debug", "a", "--level", "info"], ["logs", "--wait"]])
        {
            Assert.False(DkCommandLine.TryParse(refused, out _, out var error), string.Join(' ', refused));
            Assert.NotEqual("", error);
        }
    }

    private static GdbFakeApp Logging(int count)
    {
        var app = new GdbFakeApp { Answer = Status.Ok };
        for (var i = 0; i < count; i++)
            app.Events.Add(($"app.a{i % 7}", (LogLevel)(i % 4), (ulong)i * 1000, "event " + i + new string('.', i * 37 % 1000)));
        return app;
    }

    private async Task<string> ReadAsync(GdbFakeApp app, LogFilter filter)
    {
        using var machine = new DkDebugTests.Machine(app, "x64");
        using var client = await machine.ConnectAsync();
        return await SystemLogReader.ReadAsync(new DebugLine(client.GetStream(), Patience), filter, follow: false, _shown.Add, _said.Add, TestContext.Current.CancellationToken);
    }

    private static string Hex(string text) => Convert.ToHexStringLower(Encoding.ASCII.GetBytes(text));

    private static string Packet(string data) => $"${data}#{(byte)data.Sum(c => c):x2}";

    /// <summary>Gives a few bytes at a time, and changes a digit now and then.</summary>
    private sealed class BadLine(Stream line) : Stream
    {
        private const int Between = 20_011;
        private readonly Random _random = new(207);
        private int _since;

        public int Damaged { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await line.ReadAsync(buffer[..Math.Min(buffer.Length, _random.Next(1, 200))], cancellationToken);
            for (var i = 0; i < read; i++)
            {
                if (++_since < Between || buffer.Span[i] is not ((byte)'2' or (byte)'4' or (byte)'6'))
                    continue;
                buffer.Span[i]++;
                (_since, Damaged) = (0, Damaged + 1);
            }

            return read;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => line.WriteAsync(buffer, cancellationToken);

        public override void Flush() => line.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => line.Write(buffer, offset, count);
    }
}
