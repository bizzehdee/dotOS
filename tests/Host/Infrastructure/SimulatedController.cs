using DotKernel.AcpiSubsystem.EmbeddedControl;

namespace DotKernel.Tests.Host.Infrastructure;

/// <summary>
/// An Embedded Controller (#64) with 256 bytes, a queue of events, and time that passes as it is looked at. It fails a test
/// that writes before the controller has taken the last byte, or reads a byte that is not there.
/// </summary>
internal sealed class SimulatedController : IControllerRegisters
{
    private const ulong Look = 1_000;
    private const ulong LongPause = 1_000_000;

    private readonly Queue<byte> _taken = [];
    private ulong _busyUntil;
    private ulong _answerAt;
    private byte? _answer;          // on its way
    private byte? _output;          // in the output buffer, until it is read or the next answer replaces it

    public byte[] Memory { get; } = new byte[256];

    public Queue<byte> Events { get; } = [];

    /// <summary>Everything that was sent: commands as "c80", data as "d12".</summary>
    public List<string> Sent { get; } = [];

    /// <summary>How long it takes to take a byte, and to answer.</summary>
    public ulong TakeTime { get; set; } = 5_000;

    public ulong AnswerTime { get; set; } = 20_000;

    public bool IsAbsent { get; set; }

    public bool IsRefused { get; set; }

    public ulong Now { get; private set; }

    public ulong Nanoseconds => Now += Look;

    public void Pause(ulong waited) => Now += waited < LongPause ? Look : LongPause;

    /// <summary>Until when the firmware has the lock (#66).</summary>
    public ulong LockedUntil { get; set; }

    public int LocksHeld { get; private set; }

    public bool TryTakeLock()
    {
        if (Now < LockedUntil)
            return false;
        LocksHeld++;
        return true;
    }

    public void GiveLock() => LocksHeld--;

    public void Advance(ulong nanoseconds) => Now += nanoseconds;

    /// <summary>Puts a byte in the output buffer that nothing asked for.</summary>
    public void LeaveByte(byte value) => _output = value;

    public bool TryRead(bool status, out byte value)
    {
        value = 0xFF;
        if (IsRefused || IsAbsent)
            return !IsRefused;
        Arrive();
        if (status)
        {
            value = (byte)((_output != null ? 0x01 : 0) | (Now < _busyUntil ? 0x02 : 0) | (Events.Count > 0 ? 0x20 : 0));
            return true;
        }

        Assert(_output != null, "read a byte that is not there");
        value = _output!.Value;
        _output = null;
        return true;
    }

    public bool TryWrite(bool command, byte value)
    {
        if (IsRefused || IsAbsent)
            return !IsRefused;
        Assert(Now >= _busyUntil, "wrote before the last byte was taken");
        Arrive();
        Assert(LocksHeld == 1, "sent without the lock");
        Sent.Add((command ? "c" : "d") + value.ToString("X2"));
        _busyUntil = Now + TakeTime;
        if (command)
            _taken.Clear();
        _taken.Enqueue(value);
        switch (_taken.ToArray())
        {
            case [0x80, var address]:
                Answer(Memory[address]);
                break;
            case [0x81, var address, var data]:
                Memory[address] = data;
                break;
            case [0x84]:
                Answer(Events.TryDequeue(out var number) ? number : (byte)0);
                break;
        }

        return true;
    }

    private void Arrive()
    {
        if (_answer == null || Now < _answerAt)
            return;
        _output = _answer;
        _answer = null;
    }

    private void Answer(byte value) => (_answer, _answerAt) = (value, _busyUntil + AnswerTime);

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
