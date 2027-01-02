using System.Net.Sockets;
using System.Text;
using DotOS.Abi;
using DotOS.DebugSubsystem;
using DotOS.Interfaces;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>App 7, "demo": threads 1 and 3, whose register words are 0x100 × thread + index; two pages, and a string.</summary>
internal sealed class GdbFakeApp : IDebugTarget
{
    public const ulong Memory = 0x40_0000;
    public const ulong LoadAddress = 0x1234_5678_9000;

    private readonly byte[] _memory;
    private readonly Queue<(ulong Thread, int Signal, bool IsBreakpoint)> _stops = new();
    private readonly Dictionary<ulong, ulong[]> _words = new() { [1] = Words(1), [3] = Words(3) };

    public GdbFakeApp()
        : this([.. Enumerable.Range(0, 0x2000).Select(i => (byte)i)]) => Encoding.ASCII.GetBytes("a string in the app\0").CopyTo(_memory, 0x1000);

    /// <param name="memory">What is at <see cref="Memory"/>, instead of the pages and the string.</param>
    public GdbFakeApp(byte[] memory) => _memory = memory;

    public Status Answer { get; set; } = Status.WouldBlock;

    public bool FaultOnContinue { get; init; }

    public bool Attached { get; private set; }

    public bool Stopped { get; private set; }

    public bool Detached { get; private set; }

    public Status Enable() => Answer;

    /// <summary>The system's log; the first has the number <see cref="Dropped"/>.</summary>
    public List<(string Component, LogLevel Level, ulong Time, string Message)> Events { get; } = [];

    public int Dropped { get; set; }

    public Status LogEvent(ulong index, out ulong number, out string component, out LogLevel level, out ulong time, out string message)
    {
        (number, component, level, time, message) = (0, "", LogLevel.Debug, 0, "");
        if (Answer != Status.Ok)
            return Status.MissingRights;
        lock (Events)
        {
            var at = Math.Max((int)index - Dropped, 0);
            if (at >= Events.Count)
                return Status.NotFound;
            (component, level, time, message) = Events[at];
            number = (ulong)(at + Dropped);
            return Status.Ok;
        }
    }

    public Status App(uint index, out ulong id, out string name)
    {
        (id, name) = (7, "demo");
        return Answer != Status.Ok ? Status.MissingRights : index == 0 ? Status.Ok : Status.NotFound;
    }

    /// <summary>Where every thread is, instead of at its word.</summary>
    public ulong StoppedAt
    {
        init => _words[1][32] = _words[3][32] = value;
    }

    /// <summary>When not 0, the app runs: a step goes on by that much, and everything else to the next breakpoint.</summary>
    public ulong InstructionBytes { get; init; }

    public Status Attach(ulong id, out ulong loadAddress)
    {
        loadAddress = 0;
        if (Answer != Status.Ok || id != 7)
            return Status.MissingRights;
        loadAddress = LoadAddress;
        Attached = Stopped = true;
        return Status.Ok;
    }

    /// <summary>What <see cref="Start"/> was asked for.</summary>
    public (string Name, string Arguments)? Started { get; private set; }

    public bool Killed { get; private set; }

    public Status Start(string name, string arguments, out ulong id)
    {
        id = 0;
        if (Answer != Status.Ok)
            return Status.MissingRights;
        if (name != "demo")
            return Status.NotFound;
        (Started, id) = ((name, arguments), 7);
        return Status.Ok;
    }

    public bool Kill()
    {
        (Killed, Attached) = (true, false);
        return true;
    }

    public void Detach() => (Detached, Stopped) = (true, false);

    public void Stop() => Stopped = true;

    /// <summary>What a thread has come to, for the next <see cref="TakeStop"/>.</summary>
    public void Fault(ulong thread, int signal) => _stops.Enqueue((thread, signal, false));

    /// <summary>The same, at a breakpoint.</summary>
    public void Hit(ulong thread) => _stops.Enqueue((thread, GdbServer.SignalTrap, true));

    /// <summary>The last plan that was not held up by a stop.</summary>
    public ResumePlan? Plan { get; private set; }

    public SortedSet<ulong> Breakpoints { get; } = [];

    public void Resume(ResumePlan plan)
    {
        if (_stops.Count != 0)
            return;
        (Plan, Stopped) = (plan, false);
        if (FaultOnContinue)
            Fault(1, GdbServer.SignalSegment);
        if (InstructionBytes == 0)
            return;
        ref var at = ref _words[plan.Step == 0 ? 1 : plan.Step][32];
        var from = at;
        at = plan.Step != 0 ? at + InstructionBytes : Breakpoints.First(b => b >= from);
        _stops.Enqueue((plan.Step == 0 ? 1 : plan.Step, GdbServer.SignalTrap, plan.Step == 0));
    }

    public bool TakeStop(out ulong thread, out int signal, out bool isBreakpoint)
    {
        (thread, signal, isBreakpoint) = (0, 0, false);
        if (!_stops.TryDequeue(out var stop))
            return false;
        Stopped = true;
        (thread, signal, isBreakpoint) = stop;
        return true;
    }

    public ulong[] Threads() => [1, 3];

    public ulong[] Registers(ulong thread) => [.. _words[thread]];

    public bool SetRegisters(ulong thread, ulong[] words)
    {
        _words[thread] = [.. words];
        return true;
    }

    public bool Write(ulong address, ReadOnlySpan<byte> bytes)
    {
        if (address < Memory || address - Memory > (ulong)_memory.Length || (ulong)bytes.Length > (ulong)_memory.Length - (address - Memory))
            return false;
        bytes.CopyTo(_memory.AsSpan((int)(address - Memory)));
        return true;
    }

    public bool SetBreakpoint(ulong address) => address - Memory < (ulong)_memory.Length && (Breakpoints.Add(address) || true);

    public void ClearBreakpoint(ulong address) => Breakpoints.Remove(address);

    public bool Read(ulong address, Span<byte> destination)
    {
        if (address < Memory || address - Memory > (ulong)_memory.Length || (ulong)destination.Length > (ulong)_memory.Length - (address - Memory))
            return false;
        _memory.AsSpan((int)(address - Memory), destination.Length).CopyTo(destination);
        return true;
    }

    private static ulong[] Words(ulong thread) => [.. Enumerable.Range(0, 36).Select(i => 0x100 * thread + (ulong)i)];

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
        }
    }
}
