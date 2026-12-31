using DotOS.Drivers;
using Xunit;

namespace DotOS.Tests.Analyzers.Block;

public enum CardKind
{
    /// <summary>From before version 2: it knows no CMD8.</summary>
    Version1,

    Standard,

    High,
}

/// <summary>A card (#133) that answers as the SD specification says, and refuses what comes at the wrong time.</summary>
internal sealed class SimulatedCard(CardKind kind, ulong blocks)
{
    private const uint Idle = 0, Ready = 1, Identified = 2, StandBy = 3, Transfer = 4, Sending = 5, Receiving = 6, Programming = 7;
    private const uint Illegal = 1 << 22;
    private readonly Dictionary<ulong, byte> _bytes = [];
    private uint _state;
    private uint _errors;
    private uint _address;
    private bool _isApplication;
    private int _powerUps = 3;
    private int _busy;
    private ulong _at;

    public uint Serial { get; init; } = 0x1234;

    public bool IsProtected { get; init; }

    public bool IsWide { get; private set; }

    /// <summary>How many times it says after a write that it is busy.</summary>
    public int BusyLooks { get; set; } = 1;

    public byte[] Contents(ulong block, uint count) => [.. Enumerable.Range(0, (int)count * 512).Select(i => _bytes.GetValueOrDefault(block * 512 + (ulong)i))];

    public byte Read()
    {
        Assert.Equal(Sending, _state);
        return _bytes.GetValueOrDefault(_at++);
    }

    public void Write(byte value)
    {
        Assert.Equal(Receiving, _state);
        _bytes[_at++] = value;
    }

    /// <summary>The end of the only block of a CMD17 or CMD24.</summary>
    public void EndSingle() => _state = _state == Receiving ? Program() : Transfer;

    /// <summary>The answer, the lowest word first; null for none.</summary>
    public uint[]? Command(uint command, uint argument)
    {
        var isApplication = _isApplication;
        _isApplication = false;
        switch (command)
        {
            case 0:
                (_state, _errors, IsWide, _address, _powerUps) = (Idle, 0, false, 0, 3);
                return null;
            case 8 when _state == Idle:
                return kind == CardKind.Version1 ? null : [argument & 0xFFF];
            case 55 when _state == Idle || argument == _address:
                _isApplication = true;
                return Status();
            case 41 when isApplication && _state == Idle:
                if (--_powerUps > 0)
                    return [0x00FF_8000];
                Assert.Equal(kind != CardKind.Version1, (argument & 1 << 30) != 0);
                _state = Ready;
                return [0x80FF_8000 | (kind == CardKind.High ? 1u << 30 : 0)];
            case 2 when _state == Ready:
                _state = Identified;
                return [Serial << 24 | 0x01A0_01, 0x4410_0000 | Serial >> 8, 'O' << 24 | 'T' << 16 | 'S' << 8 | 'D', 0x0344_4B00 | 'D'];
            case 3 when _state == Identified:
                (_state, _address) = (StandBy, 0xB3E7_0000);
                return [_address | 0x500];
            case 9 when _state == StandBy && argument == _address:
                return Description();
            case 7 when _state == StandBy && argument == _address:
                return Enter(Transfer);
            case 13 when argument == _address:
                return Status();
            case 6 when isApplication && _state == Transfer && argument == 2:
                IsWide = true;
                return Status();
            case 16 when _state == Transfer && argument == 512:
                return Status();
            case 17 or 18 when _state == Transfer:
                return Start(argument, Sending);
            case 24 or 25 when _state == Transfer && !IsProtected:
                return Start(argument, Receiving);
            case 12 when _state is Sending or Receiving:
                // Read to its end, it may say that there was no more.
                if (_state == Sending && _at == blocks * 512)
                    _errors |= 1u << 31;
                return Enter(_state == Receiving ? Program() : Transfer);
            default:
                _errors |= Illegal;
                return null;
        }
    }

    private uint Program()
    {
        _busy = BusyLooks;
        return Programming;
    }

    private uint[] Start(uint argument, uint state)
    {
        _at = kind == CardKind.High ? argument * 512ul : argument;
        Assert.True(_at % 512 == 0 && _at < blocks * 512, $"started at byte {_at}");
        return Enter(state);
    }

    // The state in an answer is the one from before.
    private uint[] Enter(uint state)
    {
        var answer = Status();
        _state = state;
        return answer;
    }

    private uint[] Status()
    {
        if (_state == Programming && _busy-- <= 0)
            _state = Transfer;
        var answer = _errors | _state << 9 | (_state == Programming ? 0u : 1 << 8);
        _errors = 0;
        return [answer];
    }

    private uint[] Description()
    {
        var words = new uint[4];
        void Set(int first, int count, uint value)
        {
            for (var i = 0; i < count; i++)
                words[(first + i) / 32] |= (value >> i & 1) << ((first + i) % 32);
        }

        if (kind == CardKind.High)
        {
            Set(126, 2, 1);
            Set(48, 22, (uint)(blocks / 1024 - 1));
        }
        else
        {
            Set(80, 4, 10);                                     // blocks of 1024 bytes
            Set(47, 3, 3);                                      // 32 of them in a unit
            Set(62, 12, (uint)(blocks / 2 / 32 - 1));
        }

        Set(12, 1, IsProtected ? 1u : 0);
        return words;
    }
}

/// <summary>The BCM2835's SD host controller (#133), as far as Linux's driver for it shows how it behaves.</summary>
internal sealed class SimulatedSdHost : RegisterBlock
{
    private const uint AlternateRead = 4, AlternateWrite = 10, DataState = 1;
    private readonly Queue<uint> _buffer = [];
    private readonly uint[] _answer = new uint[4];
    private uint _command, _argument, _status, _machine, _bytes, _blocks, _divider, _configuration, _failure;
    private int _left, _failures;
    private bool _isRead, _isMany, _isPowered;

    public SimulatedCard? Card { get; set; }

    /// <summary>In nanoseconds.</summary>
    public ulong Now { get; set; }

    public Action? Looked { get; set; }

    public bool IsWide => (_configuration & 4) != 0;

    /// <summary>With the core clock at its fastest.</summary>
    public uint Hertz => 400_000_000 / (_divider + 2);

    public uint FastestIdentification { get; private set; }

    public override ulong Length => 0x100;

    public override bool IsGone => false;

    public void FailTransfers(int count, uint error) => (_failures, _failure) = (count, error);

    public override uint Read32(ulong offset)
    {
        switch (offset)
        {
            case 0x00:
                return _command;
            case >= 0x10 and <= 0x1C:
                return _answer[(offset - 0x10) / 4];
            case 0x20:
                return _status;
            case 0x34:
                return _machine & ~0x1F0u | (uint)_buffer.Count << 4;
            case 0x40:
                Assert.NotEmpty(_buffer);
                var word = _buffer.Dequeue();
                Fill();
                return word;
            default:
                Assert.Fail($"read at 0x{offset:x}");
                return 0;
        }
    }

    public override void Write32(ulong offset, uint value)
    {
        switch (offset)
        {
            case 0x00:
                _command = value & 0x7FFF;
                if ((value & 0x8000) != 0)
                    Send();
                break;
            case 0x04:
                _argument = value;
                break;
            case 0x08:
                break;
            case 0x0C:
                _divider = value;
                break;
            case 0x20:
                _status &= ~value;
                break;
            case 0x30:
                _isPowered = value == 1;
                _machine = 0;
                _buffer.Clear();
                break;
            case 0x34:
                _machine = (value & 1 << 19) != 0 ? DataState : value;
                break;
            case 0x38:
                _configuration = value;
                break;
            case 0x3C:
                _bytes = value;
                break;
            case 0x50:
                _blocks = value;
                break;
            case 0x40:
                Assert.True(_buffer.Count < 16, "The buffer was full.");
                Assert.True(_left > 0, "The card was sent more than was asked for.");
                for (var i = 0; i < 4; i++)
                    Card?.Write((byte)(value >> (i * 8)));
                _left -= 4;
                End();
                break;
            default:
                Assert.Fail($"write at 0x{offset:x}");
                break;
        }
    }

    private void Send()
    {
        Looked?.Invoke();
        Assert.True(_isPowered && (_machine & 0xF) is 0 or DataState or AlternateRead or AlternateWrite, $"command in state {_machine & 0xF}");
        var number = _command & 0x3F;
        if (number == 0)
            FastestIdentification = Math.Max(FastestIdentification, Hertz);
        var answer = Card?.Command(number, _argument);
        if ((_command & 0x400) != 0)
            return;
        if (answer == null || (answer.Length == 4) != ((_command & 0x200) != 0))
        {
            _command |= 0x4000;
            _status |= 0x40;
            return;
        }

        answer.CopyTo(_answer, 0);
        // This answer has no checksum.
        if (number == 41)
        {
            _command |= 0x4000;
            _status |= 0x10;
        }

        if ((_command & 0xC0) == 0)
            return;
        Assert.Equal(512u, _bytes);
        Assert.Equal(IsWide, Card!.IsWide);
        (_isRead, _isMany, _left) = ((_command & 0x40) != 0, number is 18 or 25, (int)(_bytes * _blocks));
        Assert.True(_isMany || _blocks == 1);
        if (_failures > 0)
        {
            _failures--;
            _status |= _failure;
            _machine = _isRead ? AlternateRead : AlternateWrite;
            return;
        }

        _machine = _isRead ? 2u : 3;
        Fill();
    }

    private void Fill()
    {
        while (_isRead && _left > 0 && _buffer.Count < 16)
        {
            var word = 0u;
            for (var i = 0; i < 4; i++)
                word |= (uint)Card!.Read() << (i * 8);
            _buffer.Enqueue(word);
            _left -= 4;
            End();
        }
    }

    private void End()
    {
        if (_left != 0)
            return;
        _machine = _isMany ? _isRead ? AlternateRead : AlternateWrite : DataState;
        if (!_isMany)
            Card?.EndSingle();
    }

    public override byte Read8(ulong offset) => throw new NotSupportedException();

    public override ushort Read16(ulong offset) => throw new NotSupportedException();

    public override ulong Read64(ulong offset) => throw new NotSupportedException();

    public override void Write8(ulong offset, byte value) => throw new NotSupportedException();

    public override void Write16(ulong offset, ushort value) => throw new NotSupportedException();

    public override void Write64(ulong offset, ulong value) => throw new NotSupportedException();
}
