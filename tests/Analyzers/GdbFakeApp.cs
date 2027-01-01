using System.Net.Sockets;
using System.Text;
using DotOS.Abi;
using DotOS.DebugSubsystem;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>App 7, "demo": threads 1 and 3, whose register words are 0x100 × thread + index; two pages, and a string.</summary>
internal sealed class GdbFakeApp : IDebugTarget
{
    public const ulong Memory = 0x40_0000;
    public const ulong LoadAddress = 0x1234_5678_9000;

    private readonly byte[] _memory;

    public GdbFakeApp()
        : this([.. Enumerable.Range(0, 0x2000).Select(i => (byte)i)]) => Encoding.ASCII.GetBytes("a string in the app\0").CopyTo(_memory, 0x1000);

    /// <param name="memory">What is at <see cref="Memory"/>, instead of the pages and the string.</param>
    public GdbFakeApp(byte[] memory) => _memory = memory;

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

    /// <summary>The stub for one GDB, until it leaves.</summary>
    public static async Task Serve(TcpListener listener, GdbFakeApp app, string architecture)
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
}
