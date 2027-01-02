using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using DotOS.Abi;
using DotOS.DebugSubsystem;
using DotOS.Tests.Integration.Infrastructure;
using DotOS.Tools.Dk;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>
/// <c>dk debug</c> (#197) against the Debug subsystem's own protocol code over a made-up app: the way to an attached app, each refusal, and a real GDB
/// that takes over on the same line.
/// </summary>
public sealed class DkDebugTests : IDisposable
{
    private const int CodeBytes = 0x1800;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);
    private readonly string _file = Path.Combine(AppContext.BaseDirectory, "dk-debug-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _said = [];

    public void Dispose() => File.Delete(_file);

    [Theory]
    [InlineData("x64", "demo")]
    [InlineData("arm64", "demo")]
    [InlineData("riscv64", "7")]
    public async Task AnAppIsAttachedByNameOrNumber(string arch, string wanted)
    {
        var app = Running(arch);
        string? askedFor = null;
        var (found, problem) = await Attach(app, arch, wanted, name => askedFor = name);
        Assert.Equal("", problem);
        Assert.Equal(new DebuggedApp("demo", arch, _file), found);
        Assert.Equal($"{arch}/demo", askedFor);
        Assert.True(app is { Attached: true, Stopped: true, Detached: false });
        Assert.Empty(_said);
    }

    [Theory]
    [InlineData("x64", "")]
    [InlineData("arm64", "one two")]
    [InlineData("riscv64", "")]
    public async Task AnAppIsStartedAndAttached(string arch, string arguments)
    {
        var app = Running(arch);
        var (found, problem) = await Attach(app, arch, "demo", _ => { }, arguments);
        Assert.Equal("", problem);
        Assert.Equal(new DebuggedApp("demo", arch, _file), found);
        Assert.Equal(("demo", arguments), app.Started);
        Assert.True(app is { Attached: true, Stopped: true, Detached: false, Killed: false });
    }

    [Fact]
    public async Task AnAppThatIsNotThereIsNotStarted()
    {
        var app = Running("x64");
        Assert.Contains("has no app other", (await Attach(app, "x64", "other", _ => { }, "")).Problem, StringComparison.Ordinal);
        Assert.Null(app.Started);
    }

    /// <summary>One that runs already goes on, but one that was only started for this is ended.</summary>
    [Fact]
    public async Task AStartedAppOfAnotherBuildIsEnded()
    {
        var app = Running("x64");
        var code = Code();
        code[0] ^= 1;
        await File.WriteAllBytesAsync(_file, Program("x64", code), TestContext.Current.CancellationToken);
        Assert.Contains("is not what runs as demo", (await Attach(app, "x64", "demo", _ => { }, "")).Problem, StringComparison.Ordinal);
        Assert.True(app is { Killed: true, Detached: false });
    }

    /// <summary>The person is told once where to answer, and it goes on by itself after the yes.</summary>
    [Fact]
    public async Task ItWaitsForTheOwner()
    {
        var app = Running("x64");
        app.Answer = Status.WouldBlock;
        var attaching = Attach(app, "x64", "demo", _ => { });
        await Task.Delay(TimeSpan.FromSeconds(1.5), TestContext.Current.CancellationToken);
        Assert.False(attaching.IsCompleted);
        Assert.False(app.Attached);
        app.Answer = Status.Ok;
        Assert.NotNull((await attaching).App);
        Assert.Contains("answer there", Assert.Single(_said), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANoIsFinal()
    {
        var app = Running("x64");
        app.Answer = Status.MissingRights;
        Assert.Contains("did not allow", (await Attach(app, "x64", "demo", _ => { })).Problem, StringComparison.Ordinal);
        Assert.False(app.Attached);
    }

    [Theory]
    [InlineData("other")]
    [InlineData("dem")]
    [InlineData("70")]
    public async Task AnUnknownAppIsReportedWithThoseThereAre(string wanted)
    {
        var app = Running("x64");
        Assert.Equal($"no app {wanted} runs; these do: demo", (await Attach(app, "x64", wanted, _ => { })).Problem);
        Assert.False(app.Attached);
    }

    /// <summary>One changed byte in the code is another build: nobody should see the wrong lines. The app goes on.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(CodeBytes - 1)]
    public async Task AnotherBuildIsRefusedAndTheAppGoesOn(int changed)
    {
        var code = Code();
        code[changed] ^= 1;
        var app = new GdbFakeApp(code) { Answer = Status.Ok };
        await File.WriteAllBytesAsync(_file, Program("x64", Code()), TestContext.Current.CancellationToken);
        Assert.Contains("is not what runs as demo", (await Attach(app, "x64", "demo", _ => { })).Problem, StringComparison.Ordinal);
        Assert.True(app is { Detached: true, Stopped: false });
    }

    /// <summary>A program may be there twice, from the image and from a package: the one that runs is taken, whichever comes first.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OfTwoBuildsTheRunningOneIsTaken(bool isFirst)
    {
        var app = Running("x64");
        var other = _file + ".other";
        var code = Code();
        code[CodeBytes / 2]++;
        code[0]++;
        await File.WriteAllBytesAsync(other, Program("x64", code), TestContext.Current.CancellationToken);
        try
        {
            using var machine = new Machine(app, "x64");
            using var client = await machine.ConnectAsync();
            var (found, problem) = await AppDebugging.AttachAsync(new DebugLine(client.GetStream(), Patience), "demo", null, (_, _) => isFirst ? [_file, other] : [other, _file], _said.Add,
                TestContext.Current.CancellationToken);
            Assert.Equal("", problem);
            Assert.Equal(_file, found!.Program);
        }
        finally
        {
            File.Delete(other);
        }
    }

    [Fact]
    public async Task AFileThatIsNoneOrForAnotherMachineIsRefusedBeforeAttaching()
    {
        var app = Running("x64");
        await File.WriteAllBytesAsync(_file, Program("arm64", Code()), TestContext.Current.CancellationToken);
        Assert.Contains("is for arm64, and the machine is x64", (await Attach(app, "x64", "demo", _ => { })).Problem, StringComparison.Ordinal);
        await File.WriteAllTextAsync(_file, "text", TestContext.Current.CancellationToken);
        Assert.Contains("is no program", (await Attach(app, "x64", "demo", _ => { })).Problem, StringComparison.Ordinal);
        File.Delete(_file);
        Assert.Contains("there is no program file", (await Attach(app, "x64", "demo", _ => { })).Problem, StringComparison.Ordinal);
        Assert.False(app.Attached);
    }

    /// <summary>Another debugger on the line, or a machine that is not up: the connection stands, and nothing comes.</summary>
    [Fact]
    public async Task ASilentLineIsReported()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, TestContext.Current.CancellationToken);
        var (found, problem) = await AppDebugging.AttachAsync(new DebugLine(client.GetStream(), TimeSpan.FromMilliseconds(300)), "demo", null, (_, _) => [_file], _said.Add, TestContext.Current.CancellationToken);
        Assert.Null(found);
        Assert.Contains("does not answer", problem, StringComparison.Ordinal);
    }

    /// <summary>What the machine says is not trusted: nonsense ends in a message, never in a crash or for ever.</summary>
    [Fact]
    public async Task NonsenseFromTheMachineEndsInAMessage()
    {
        var random = new Random(197);
        for (var round = 0; round < 200; round++)
        {
            var bytes = new byte[random.Next(1, 400)];
            for (var i = 0; i < bytes.Length; i++)
                bytes[i] = random.Next(4) == 0 ? (byte)"$#+OTl"[random.Next(6)] : (byte)random.Next(256);
            var (found, problem) = await AppDebugging.AttachAsync(new DebugLine(new Babble(bytes), Patience), "demo", null, (_, _) => [_file], _said.Add, TestContext.Current.CancellationToken);
            Assert.Null(found);
            Assert.NotEqual("", problem);
        }
    }

    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task ARealGdbTakesOver(string arch)
    {
        var app = Running(arch);
        using var machine = new Machine(app, arch);
        DebuggedApp? found;
        using (var client = await machine.ConnectAsync())
            (found, _) = await AppDebugging.AttachAsync(new DebugLine(client.GetStream(), Patience), "demo", null, (_, _) => [_file], _said.Add, TestContext.Current.CancellationToken);
        Assert.NotNull(found);
        Assert.True(app.Stopped);

        var printers = Path.Combine(AppContext.BaseDirectory, "no-printers.py");
        var arguments = DkCommandLine.Gdb(found.Program, ["source " + printers], machine.Port, ["-nx", "-batch", "-ex", "info threads", "-ex", "x/2xb 0x400000", "-ex", "detach"]);
        var gdb = await ExternalProcess.RunAsync("gdb-multiarch", arguments, AppContext.BaseDirectory, TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        Assert.Contains("Thread 3", gdb.StandardOutput, StringComparison.Ordinal);
        Assert.Contains($"0x{Code()[0]:x2}\t0x{Code()[1]:x2}", gdb.StandardOutput, StringComparison.Ordinal);
        Assert.True(app.Detached, gdb.Transcript);
    }

    /// <summary>An editor's GDB gets everything but the connection, which the editor makes.</summary>
    [Fact]
    public void AnEditorConnectsItself()
    {
        var app = new DebuggedApp("demo", "x64", "/p/demo");
        Assert.Equal(["-q", "-iex", "source /p.py", "/p/demo", "-ex", "target remote 127.0.0.1:4446", "-tui"], DkCommandLine.Gdb(app.Program, ["source /p.py"], 4446, ["-tui"]));
        foreach (string[] extra in new string[][] { ["-i", "dap"], ["-i=dap"], ["--interpreter=mi"], ["--interpreter", "dap"] })
            Assert.DoesNotContain(DkCommandLine.Gdb(app.Program, ["source /p.py"], 4446, extra), argument => argument.Contains("target remote", StringComparison.Ordinal));
    }

    private GdbFakeApp Running(string arch)
    {
        File.WriteAllBytes(_file, Program(arch, Code()));
        return new GdbFakeApp(Code()) { Answer = Status.Ok };
    }

    private async Task<(DebuggedApp? App, string Problem)> Attach(GdbFakeApp app, string arch, string wanted, Action<string> asked, string? arguments = null)
    {
        using var machine = new Machine(app, arch);
        using var client = await machine.ConnectAsync();
        return await AppDebugging.AttachAsync(new DebugLine(client.GetStream(), Patience), wanted, arguments, (a, name) =>
        {
            asked($"{a}/{name}");
            return [_file + ".none", _file];
        }, _said.Add, TestContext.Current.CancellationToken);
    }

    private static byte[] Code()
    {
        var code = new byte[CodeBytes];
        new Random(7).NextBytes(code);
        return code;
    }

    // One executable segment, which the made-up app has at its memory.
    private static byte[] Program(string arch, byte[] code)
    {
        const int codeAt = 0x1000;
        var file = new byte[codeAt + code.Length];
        byte[] identity = [0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1];
        identity.CopyTo(file, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(16), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(18), arch switch { "x64" => 62, "arm64" => 183, _ => 243 });
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(32), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(52), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(54), 56);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(56), 1);
        var header = file.AsSpan(64);
        BinaryPrimitives.WriteUInt32LittleEndian(header, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], 5);
        BinaryPrimitives.WriteUInt64LittleEndian(header[8..], codeAt);
        BinaryPrimitives.WriteUInt64LittleEndian(header[16..], unchecked(GdbFakeApp.Memory - GdbFakeApp.LoadAddress));
        BinaryPrimitives.WriteUInt64LittleEndian(header[32..], (ulong)code.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(header[40..], (ulong)code.Length);
        code.CopyTo(file, codeAt);
        return file;
    }

    /// <summary>One protocol server for whoever connects, one after the other, as on the machine's line, which does not tell it who is there.</summary>
    internal sealed class Machine : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private NetworkStream? _line;

        public Machine(GdbFakeApp app, string arch)
        {
            _listener.Start();
            _ = ServeAsync(new GdbServer(app, RegisterLayout.For(arch), bytes => _line!.Write(bytes)));
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public async Task<TcpClient> ConnectAsync()
        {
            var client = new TcpClient { NoDelay = true };
            await client.ConnectAsync(IPAddress.Loopback, Port, TestContext.Current.CancellationToken);
            return client;
        }

        public void Dispose() => _listener.Dispose();

        private async Task ServeAsync(GdbServer server)
        {
            var buffer = new byte[512];
            while (true)
            {
                using var client = await _listener.AcceptTcpClientAsync();
                client.NoDelay = true;
                _line = client.GetStream();
                int read;
                while ((read = await _line.ReadAsync(buffer)) != 0)
                    server.Feed(buffer[..read]);
            }
        }
    }

    /// <summary>A machine that says the same bytes whatever it is asked, and then closes the line.</summary>
    internal sealed class Babble(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }
}
