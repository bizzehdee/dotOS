using System.Net;
using System.Net.Sockets;
using System.Text;
using DotOS.Abi;
using DotOS.DebugSubsystem;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>
/// The Debug subsystem's protocol (#61) over a made-up app: packets and damage, what is refused before developer mode and
/// without an app, stops, faults and the app's end; then a real GDB for each architecture.
/// </summary>
public sealed class GdbServerTests
{
    private const ulong Memory = 0x40_0000;
    private const ulong LoadAddress = 0x1234_5678_9000;

    [Fact]
    public void PacketsAreAcknowledgedAndDamageIsAskedForAgain()
    {
        var gdb = new Client();
        Assert.Equal("+$OK#9a", gdb.Raw("$!#21"));
        Assert.Equal("-", gdb.Raw("$!#22"));
        Assert.Equal("-", gdb.Raw("$!#zz"));
        Assert.Equal("$OK#9a", gdb.Raw("-"));
        Assert.Equal("", gdb.Raw("+garbage"));
        Assert.Equal("+$OK#9a", gdb.Raw("$half a pack$!#21"));
        Assert.Equal("-", gdb.Raw(Frame(new string('q', PacketReader.MaxPacket + 1))));
        Assert.Equal("+$#00", gdb.Raw(Frame(new string('z', PacketReader.MaxPacket))));
        Assert.Equal("+$OK#9a", gdb.Raw("$QStartNoAckMode#b0"));
        Assert.Equal("$OK#9a", gdb.Raw("$!#21"));
        Assert.Equal("", gdb.Raw("$!#22"));
    }

    [Fact]
    public void NothingIsGivenBeforeAnAppIsAttached()
    {
        var gdb = new Client();
        Assert.Equal("W00", gdb.Ask("?"));
        foreach (var packet in new[] { "g", "p0", "m400000,10", "T1", "Hg1", "c", "vAttach;1", "vAttach;", "vAttach;1x" })
            Assert.Equal("E01", gdb.Ask(packet));
        Assert.Equal("l", gdb.Ask("qfThreadInfo"));
        Assert.Equal("", gdb.Ask("qOffsets"));
        Assert.Equal("developer mode is off: use `monitor enable`\n", gdb.Monitor("apps"));
        Assert.Contains("the owner is being asked", gdb.Monitor("enable"));
        gdb.App.Answer = Status.Ok;
        Assert.Contains("developer mode is on", gdb.Monitor("enable"));
        Assert.Equal("7  demo\n", gdb.Monitor("apps"));
        Assert.StartsWith("commands:", gdb.Monitor("erase everything"));
        gdb.App.Answer = Status.MissingRights;
        Assert.Contains("refused", gdb.Monitor("enable"));
    }

    [Fact]
    public void AnAppIsAttachedStoppedReadAndLetGo()
    {
        var gdb = Attached();
        Assert.True(gdb.App.Stopped);
        Assert.Equal("E01", gdb.Ask("vAttach;7"));
        Assert.Equal("m1,3", gdb.Ask("qfThreadInfo"));
        Assert.Equal("QC1", gdb.Ask("qC"));
        Assert.Equal("OK", gdb.Ask("Hg3"));
        Assert.Equal("QC3", gdb.Ask("qC"));
        Assert.Equal("E01", gdb.Ask("Hg2"));
        Assert.Equal("OK", gdb.Ask("T3"));
        Assert.Equal("E01", gdb.Ask("T2"));

        // rip: word 32 of thread 3; the segment registers and SSE are not given.
        Assert.Equal("2003000000000000", gdb.Ask("p10"));
        Assert.Equal("xxxxxxxx", gdb.Ask("p12"));
        Assert.Equal("E01", gdb.Ask("pffff"));
        Assert.Equal(1104, gdb.Ask("g").Length);

        Assert.Equal("00010203", gdb.Ask("m400000,4"));
        Assert.Equal("feff", gdb.Ask("m4000fe,2"));
        Assert.Equal("fcfdfeff", gdb.Ask("m401ffc,20"));     // up to the end of what is mapped
        Assert.Equal("E01", gdb.Ask("m0,4"));
        Assert.Equal("E01", gdb.Ask("mffffffffffffffff,4"));
        Assert.Equal("E01", gdb.Ask("m10000000000000000,4"));
        Assert.Equal("", gdb.Ask("m400000,0"));

        foreach (var packet in new[] { "M400000,1:00", "P0=00", "G00", "k" })
            Assert.Equal("E01", gdb.Ask(packet));
        foreach (var packet in new[] { "Z0,400000,1", "X400000,0:", "s", "vCont?", "vRun;x", "vKill;7", "R00" })
            Assert.Equal("", gdb.Ask(packet));
        Assert.Equal("Text=123456789000;Data=123456789000;Bss=123456789000", gdb.Ask("qOffsets"));

        Assert.Equal("OK", gdb.Ask("D;7"));
        Assert.True(gdb.App.Detached);
        Assert.Equal("E01", gdb.Ask("g"));
        Assert.Equal("", gdb.Ask("qOffsets"));
    }

    [Fact]
    public void ARunningAppStopsForAnInterruptAndAFault()
    {
        var gdb = Attached();
        gdb.Send("c");
        Assert.False(gdb.App.Stopped);
        Assert.Equal("", gdb.Ask("g"));                      // not while it runs
        Assert.Equal("$T02thread:1;#" + Sum("T02thread:1;"), gdb.Raw("\x03"));
        Assert.True(gdb.App.Stopped);
        Assert.Equal("", gdb.Raw("\x03"));

        gdb.Send("c");
        gdb.Server.Faulted(3, GdbServer.SignalSegment);
        Assert.Equal("T0bthread:3;", gdb.Take());
        Assert.Equal("T0bthread:3;", gdb.Ask("?"));
        Assert.Equal("2003000000000000", gdb.Ask("p10"));
        gdb.Send("C0b");
        Assert.True(gdb.App.Delivered);
        gdb.Server.Ended(0, true);
        Assert.Equal("X0b", gdb.Take());
        Assert.Equal("W00", gdb.Ask("?"));
        Assert.False(gdb.Server.IsAttached);
    }

    /// <summary>A fault that raced the interrupt is told at the next continue, and nothing runs in between.</summary>
    [Fact]
    public void AFaultWhileStoppedIsNotLost()
    {
        var gdb = Attached();
        gdb.Server.Faulted(3, GdbServer.SignalSegment);
        Assert.Equal("", gdb.Take());
        Assert.Equal("T0bthread:3;", gdb.Ask("c"));
        Assert.True(gdb.App.Stopped);
        gdb.Send("c");
        Assert.False(gdb.App.Stopped);
        Assert.False(gdb.App.Delivered);
        gdb.Server.Ended(3, false);
        Assert.Equal("W03", gdb.Take());
    }

    /// <summary>The line does not say when a GDB leaves: the next one finds the app stopped, and acknowledgements on again.</summary>
    [Fact]
    public void ANewGdbTakesOverFromOneThatLeft()
    {
        var gdb = Attached();
        gdb.Send("c");
        Assert.False(gdb.App.Stopped);
        gdb.Acknowledged = true;
        Assert.StartsWith("PacketSize=", gdb.Ask("qSupported:swbreak+"));
        Assert.True(gdb.App.Stopped);
        Assert.Equal("T02thread:1;", gdb.Ask("?"));
    }

    /// <summary>Whatever comes in, the server neither fails nor touches an app it was not attached to.</summary>
    [Fact]
    public void RandomInputDoesNoHarm()
    {
        var random = new Random(61);
        var gdb = new Client();
        var letters = "$#}+-\x03?gmpcCDHTqvQvAttach;:,0123456789abcdefxyz*"u8.ToArray();
        for (var i = 0; i < 20_000; i++)
        {
            var bytes = new byte[random.Next(1, 40)];
            for (var j = 0; j < bytes.Length; j++)
                bytes[j] = random.Next(8) == 0 ? (byte)random.Next(256) : letters[random.Next(letters.Length)];
            gdb.Server.Feed(bytes);
            var text = new string([.. bytes.Select(b => (char)b).Where(c => c is not ('$' or '#' or '}'))]);
            gdb.Server.Feed(Encoding.Latin1.GetBytes(Frame(text)));
        }

        Assert.False(gdb.App.Attached);
    }

    /// <summary>GDB itself accepts each architecture's description, attaches, and reads what the app has.</summary>
    [Theory]
    [InlineData("x64", "rip", "rsp", "rax")]
    [InlineData("arm64", "pc", "sp", "x0")]
    [InlineData("riscv64", "pc", "x2", "x10")]
    public async Task RealGdbAttachesAndReads(string architecture, string pc, string sp, string general)
    {
        var app = new FakeApp { Answer = Status.Ok, FaultOnContinue = true };
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var serving = Serve(listener, app, architecture);
        var gdb = await ExternalProcess.RunAsync(OnPath("gdb-multiarch") ? "gdb-multiarch" : "gdb", [
            "-q", "-nx", "-batch",
            "-ex", "set pagination off",
            "-ex", "set confirm off",
            "-ex", "set auto-connect-native-target off",        // or a refused `attach` goes on to a process of this machine
            "-ex", $"target extended-remote 127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}",
            "-ex", "monitor apps",
            "-ex", "attach 7",
            "-ex", "info threads",
            "-ex", "thread 2",
            "-ex", $"printf \"pc=%lx sp=%lx general=%lx\\n\", (unsigned long)${pc}, (unsigned long)${sp}, (unsigned long)${general}",
            "-ex", "x/4xb 0x400010",
            "-ex", "x/s 0x401000",
            "-ex", "continue",
            "-ex", "detach",
        ], AppContext.BaseDirectory, TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        await serving.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Contains("7  demo", gdb.Transcript);
        // Thread 3's words: 0x300 + index. x10 is general word 10; the others' first is word 0.
        Assert.True(gdb.StandardOutput.Contains($"pc=320 sp=321 general={(general == "x10" ? "30a" : "300")}", StringComparison.Ordinal), gdb.Transcript);
        Assert.True(gdb.StandardOutput.Contains("0x10\t0x11\t0x12\t0x13", StringComparison.Ordinal), gdb.Transcript);
        Assert.True(gdb.StandardOutput.Contains("\"a string in the app\"", StringComparison.Ordinal), gdb.Transcript);
        Assert.True(gdb.StandardOutput.Contains("SIGSEGV", StringComparison.Ordinal), gdb.Transcript);
        Assert.True(app.Detached, gdb.Transcript);
    }

    /// <summary>#189: with the program file, GDB knows where in the source an app is, wherever it was loaded.</summary>
    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task RealGdbNamesTheLineAnAppIsAt(string architecture)
    {
        var program = RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, architecture, "symbols", "debug-app"));
        var source = await File.ReadAllLinesAsync(Path.Combine(RepositoryLayout.RepositoryRoot, "tests", "UserPrograms", "DebugApp", "Program.cs"), TestContext.Current.CancellationToken);
        var line = Array.FindIndex(source, text => text.Contains("waiting for a debugger\"", StringComparison.Ordinal)) + 1;
        string[] plain = ["-q", "-nx", "-batch", "-ex", "set pagination off", "-ex", "set confirm off", "-ex", "set auto-connect-native-target off"];
        var name = OnPath("gdb-multiarch") ? "gdb-multiarch" : "gdb";
        var lookup = await ExternalProcess.RunAsync(name, [.. plain, "-ex", $"info line DebugApp/Program.cs:{line}", program], AppContext.BaseDirectory, TimeSpan.FromSeconds(60),
            TestContext.Current.CancellationToken);
        var found = System.Text.RegularExpressions.Regex.Match(lookup.StandardOutput, "starts at address 0x([0-9a-f]+)");
        Assert.True(found.Success, lookup.Transcript);

        var app = new FakeApp { Answer = Status.Ok, StoppedAt = LoadAddress + Convert.ToUInt64(found.Groups[1].Value, 16) };
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var serving = Serve(listener, app, architecture);
        var gdb = await ExternalProcess.RunAsync(name, [.. plain, "-ex", $"target extended-remote 127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}",
            "-ex", "attach 7", "-ex", "info line *$pc", "-ex", "detach", program], AppContext.BaseDirectory, TimeSpan.FromSeconds(60),
            TestContext.Current.CancellationToken);
        await serving.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(gdb.StandardOutput, $"Line {line} of \".*Program.cs\" .*Program__Main"), gdb.Transcript);
    }

    private static async Task Serve(TcpListener listener, FakeApp app, string architecture)
    {
        using var client = await listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
        var stream = client.GetStream();
        var server = new GdbServer(app, RegisterLayout.For(architecture), bytes => stream.Write(bytes));
        var buffer = new byte[512];
        int read;
        while ((read = await stream.ReadAsync(buffer, TestContext.Current.CancellationToken)) != 0)
        {
            server.Feed(buffer[..read]);
            if (server.IsRunning && app.FaultOnContinue)
                server.Faulted(1, GdbServer.SignalSegment);
        }
    }

    private static bool OnPath(string executable) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Any(directory => File.Exists(Path.Combine(directory, executable)));

    private static Client Attached()
    {
        var gdb = new Client();
        gdb.App.Answer = Status.Ok;
        Assert.Equal("OK", gdb.Ask("QStartNoAckMode"));
        gdb.Acknowledged = false;
        Assert.Equal("T00thread:1;", gdb.Ask("vAttach;7"));
        return gdb;
    }

    private static string Frame(string data) => "$" + data + "#" + Sum(data);

    private static string Sum(string data) => ((byte)data.Sum(c => c)).ToString("x2");

    /// <summary>GDB's end of the line, by hand.</summary>
    private sealed class Client
    {
        private readonly StringBuilder _sent = new();

        public Client() => Server = new GdbServer(App, RegisterLayout.For("x64"), bytes => _sent.Append(Encoding.Latin1.GetString(bytes)));

        public FakeApp App { get; } = new();

        public GdbServer Server { get; }

        public bool Acknowledged { get; set; } = true;

        public string Raw(string text)
        {
            Server.Feed(Encoding.Latin1.GetBytes(text));
            var sent = _sent.ToString();
            _sent.Clear();
            return sent;
        }

        public void Send(string packet) => Assert.Equal("", Ask(packet));

        /// <summary>The one packet sent since, unwrapped; empty for none or an empty one.</summary>
        public string Take()
        {
            var sent = Raw("");
            return sent.Length == 0 ? "" : Unwrap(sent);
        }

        public string Ask(string packet)
        {
            var sent = Raw(Frame(packet));
            if (Acknowledged)
            {
                Assert.StartsWith("+", sent);
                sent = sent[1..];
            }

            return sent.Length == 0 ? "" : Unwrap(sent);
        }

        /// <summary>What GDB's <c>monitor</c> would print.</summary>
        public string Monitor(string command)
        {
            var sent = Raw(Frame("qRcmd," + Convert.ToHexStringLower(Encoding.ASCII.GetBytes(command))));
            var packets = sent.TrimStart('+').Split('$', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal("OK#9a", packets[^1]);
            return string.Concat(packets[..^1].Select(p => Encoding.ASCII.GetString(Convert.FromHexString(p[1..p.IndexOf('#')]))));
        }

        private static string Unwrap(string sent)
        {
            Assert.Equal('$', sent[0]);
            var data = sent[1..sent.IndexOf('#')];
            Assert.Equal(Frame(data), sent);
            return data;
        }
    }

    /// <summary>App 7, "demo": threads 1 and 3, whose register words are 0x100 × thread + index; two pages, and a string.</summary>
    private sealed class FakeApp : IDebugTarget
    {
        private readonly byte[] _memory = [.. Enumerable.Range(0, 0x2000).Select(i => (byte)i)];

        public FakeApp() => Encoding.ASCII.GetBytes("a string in the app\0").CopyTo(_memory, 0x1000);

        public Status Answer { get; set; } = Status.WouldBlock;

        public bool FaultOnContinue { get; init; }

        public bool Attached { get; private set; }

        public bool Stopped { get; private set; }

        public bool Delivered { get; private set; }

        public bool Detached { get; private set; }

        public Status Enable() => Answer;

        public Status App(uint index, out ulong id, out string name)
        {
            (id, name) = (7, "demo");
            return Answer != Status.Ok ? Status.MissingRights : index == 0 ? Status.Ok : Status.NotFound;
        }

        /// <summary>Where every thread is, instead of at its word.</summary>
        public ulong? StoppedAt { get; init; }

        public Status Attach(ulong id, out ulong loadAddress)
        {
            loadAddress = 0;
            if (Answer != Status.Ok || id != 7)
                return Status.MissingRights;
            loadAddress = LoadAddress;
            Attached = Stopped = true;
            return Status.Ok;
        }

        public void Detach() => (Detached, Stopped) = (true, false);

        public void Stop() => Stopped = true;

        public void Continue(bool deliverFault) => (Stopped, Delivered) = (false, deliverFault);

        public ulong[] Threads() => [1, 3];

        public ulong[] Registers(ulong thread)
        {
            ulong[] words = [.. Enumerable.Range(0, 36).Select(i => 0x100 * thread + (ulong)i)];
            words[32] = StoppedAt ?? words[32];
            return words;
        }

        public bool Read(ulong address, Span<byte> destination)
        {
            if (address < Memory || address - Memory > (ulong)_memory.Length || (ulong)destination.Length > (ulong)_memory.Length - (address - Memory))
                return false;
            _memory.AsSpan((int)(address - Memory), destination.Length).CopyTo(destination);
            return true;
        }
    }
}
