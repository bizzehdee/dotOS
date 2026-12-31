using System.Buffers.Binary;
using Fault = DotOS.Tests.Analyzers.Usb.StorageFault;

namespace DotOS.Tests.Analyzers.Usb;

/// <summary>What a <see cref="SimulatedStorage"/> can do wrong with a command.</summary>
public enum StorageFault
{
    None,

    /// <summary>It does not take the command.</summary>
    RefusesCommand,

    /// <summary>Halts instead of the data, and says that it failed or not.</summary>
    HaltsData,

    /// <summary>Halts once instead of the status, which then follows.</summary>
    HaltsStatus,

    WrongTag,
    WrongSignature,
    ShortStatus,
    PhaseError,
    TooMuchLeft,

    /// <summary>Does it, but says that part of it was left out.</summary>
    SomeLeft,

    /// <summary>Does it, but nobody hears of it: the status is lost on the way.</summary>
    LosesStatus,

    /// <summary>Sends half of the data and an empty packet before the status.</summary>
    EmptyPacket,

    /// <summary>Fails for a reason that may pass.</summary>
    Aborts,
}

/// <summary>What is in a unit.</summary>
internal sealed class SimulatedMedium(int blocks, int blockBytes = 512)
{
    public byte[] Data { get; } = new byte[blocks * blockBytes];

    /// <summary>As of the last flush.</summary>
    public byte[] Durable { get; } = new byte[blocks * blockBytes];

    public int BlockBytes { get; } = blockBytes;

    /// <summary>What it says instead of its number of blocks; what is past the real ones is all at the end.</summary>
    public ulong? Claims { get; set; }

    public bool IsProtected { get; set; }

    public ulong Blocks => Claims ?? (ulong)(Data.Length / BlockBytes);
}

/// <summary>A unit, with the reason for its last failure and what it has yet to say.</summary>
internal sealed class SimulatedUnit(SimulatedMedium? medium, bool isRemovable)
{
    public SimulatedMedium? Medium { get; private set; } = medium;

    public bool IsRemovable { get; } = isRemovable;

    public byte Kind { get; set; }

    public bool IsStopped { get; set; }

    /// <summary>So many commands more find it not ready.</summary>
    public int BusyFor { get; set; }

    public bool KnowsNoFlush { get; set; }

    /// <summary>Told by the next command that fails for it, once.</summary>
    public (byte Key, byte Code)? Attention { get; set; } = (6, 0x29);

    public (byte Key, byte Code, byte Qualifier) Sense { get; set; }

    public void Change(SimulatedMedium? medium)
    {
        Medium = medium;
        IsStopped = false;
        Attention = medium is null ? null : (6, 0x28);
    }
}

/// <summary>
/// A USB disk (#84) from the Bulk-Only Transport 1.0 and the SCSI commands, behind the endpoints of a <see cref="SimulatedUsbDevice"/>. A
/// host that does anything out of order is noted in <see cref="Mistakes"/>. All of it runs under the simulated controller's lock.
/// </summary>
internal sealed class SimulatedStorage
{
    private enum Step
    {
        Command,
        Receive,
        Send,
        Status,
        Broken,
    }

    private readonly SimulatedEndpoint _in;
    private readonly SimulatedEndpoint _out;
    private Step _step;
    private uint _tag;
    private int _expected;
    private byte[] _answer = [];
    private byte _result;
    private Func<byte[], byte>? _take;
    private Fault _fault;

    public SimulatedStorage(uint speed, params SimulatedUnit[] units)
    {
        Units = units;
        Device = UsbSamples.Stick(speed);
        _in = Device.Endpoints[UsbSamples.StickIn];
        _out = Device.Endpoints[UsbSamples.StickOut];
        _in.Source = Send;
        _out.Sink = Take;
        Device.PowerLost = () =>
        {
            _step = Step.Command;
            // A reader cannot know whether the card is still the same (SPC-4 §5.8).
            foreach (var unit in Units)
                unit.Attention = (6, unit.IsRemovable ? (byte)0x28 : (byte)0x29);
        };
        Device.OnRequest = (setup, _) =>
        {
            switch (setup & 0xFFFF)
            {
                case 0xFEA1:
                    return KnowsUnits ? [(byte)(Units.Length - 1)] : null;
                case 0xFF21:
                    Resets++;
                    _step = Step.Command;
                    return [];
                default:
                    return null;
            }
        };
    }

    public SimulatedUsbDevice Device { get; }

    public SimulatedUnit[] Units { get; }

    /// <summary>Asked for each command by its first byte, unless it is REQUEST SENSE.</summary>
    public Func<byte, Fault> Fail { get; set; } = _ => Fault.None;

    /// <summary>The next REQUEST SENSE is answered with rubbish.</summary>
    public bool LosesSense { get; set; }

    public bool KnowsUnits { get; set; } = true;

    /// <summary>Takes commands and never answers.</summary>
    public bool Hangs { get; set; }

    public int Resets { get; private set; }

    public List<byte> Commands { get; } = [];

    public List<string> Mistakes { get; } = [];

    private bool Halt(SimulatedEndpoint endpoint)
    {
        endpoint.IsHalted = true;
        return false;
    }

    private bool Take(byte[] data)
    {
        if (_step == Step.Receive)
        {
            if (data.Length != _expected)
                Mistakes.Add($"{data.Length} bytes of data where {_expected} were announced");
            _step = Step.Status;
            if (_fault == Fault.HaltsData)
                return Halt(_out);
            _result = _take!(data);
            return true;
        }

        if (_step == Step.Broken)
            return Halt(_out);
        if (_step != Step.Command)
        {
            Mistakes.Add($"a command while the device is at {_step}");
            return Halt(_out);
        }

        if (data.Length != 31 || BinaryPrimitives.ReadUInt32LittleEndian(data) != 0x43425355 || data[13] >= Units.Length || data[14] is 0 or > 16 || (data[12] & 0x7F) != 0)
        {
            Mistakes.Add($"a command that is none: {Convert.ToHexString(data)}");
            return Halt(_out);
        }

        _tag = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        _expected = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8));
        var command = data[15..(15 + data[14])];
        Commands.Add(command[0]);
        _fault = command[0] == 0x03 ? LosesSense ? Fault.WrongSignature : Fault.None : Fail(command[0]);
        LosesSense &= command[0] != 0x03;
        if (_fault == Fault.RefusesCommand)
        {
            _step = Step.Broken;
            return Halt(_out);
        }

        _take = null;
        _answer = [];
        var unit = Units[data[13]];
        _result = Run(unit, command);
        var isIn = (data[12] & 0x80) != 0;
        if (_result == 0 && _expected != 0 && isIn == (_take is not null))
            Mistakes.Add($"command {command[0]:X2} with its data the wrong way");
        _step = _expected == 0 ? Step.Status : isIn ? Step.Send : Step.Receive;
        if (_result != 0)
            _take = _ => 1;
        return true;
    }

    private byte[]? Send()
    {
        if (Hangs)
            return null;
        if (_step == Step.Send)
        {
            _step = Step.Status;
            if (_fault == Fault.HaltsData)
            {
                Halt(_in);
                return null;
            }

            var data = _answer.Length > _expected ? _answer[.._expected] : _answer;
            if (_fault == Fault.EmptyPacket)
                data = data[..(data.Length / 2)];
            _answer = data;
            return data;
        }

        if (_step != Step.Status)
            return null;
        if (_fault == Fault.HaltsStatus)
        {
            _fault = Fault.None;
            Halt(_in);
            return null;
        }

        if (_fault == Fault.EmptyPacket)
        {
            _fault = Fault.SomeLeft;
            return [];
        }

        _step = Step.Command;
        var left = _result != 0 || _fault == Fault.HaltsData ? _expected : _take is null && _expected != 0 ? _expected - _answer.Length : 0;
        var status = new byte[13];
        BinaryPrimitives.WriteUInt32LittleEndian(status, _fault == Fault.WrongSignature ? 0u : 0x53425355u);
        BinaryPrimitives.WriteUInt32LittleEndian(status.AsSpan(4), _fault == Fault.WrongTag ? _tag - 1 : _tag);
        BinaryPrimitives.WriteUInt32LittleEndian(status.AsSpan(8), (uint)(_fault == Fault.TooMuchLeft ? _expected + 1 : _fault == Fault.SomeLeft ? Math.Max(left, _expected / 2) : left));
        status[12] = _fault == Fault.PhaseError ? (byte)2 : _result;
        return _fault switch
        {
            Fault.ShortStatus => status[..12],
            Fault.LosesStatus => Lose(),
            _ => status,
        };

        byte[]? Lose()
        {
            _step = Step.Broken;
            return new byte[2048];          // more than was asked for: an error on the bus
        }
    }

    private static byte Refuse(SimulatedUnit unit, byte key, byte code, byte qualifier = 0)
    {
        unit.Sense = (key, code, qualifier);
        return 1;
    }

    private byte Run(SimulatedUnit unit, byte[] command)
    {
        switch (command[0])
        {
            case 0x03:
                _answer = [0x70, 0, unit.Sense.Key, 0, 0, 0, 0, 10, 0, 0, 0, 0, unit.Sense.Code, unit.Sense.Qualifier, 0, 0, 0, 0];
                unit.Sense = default;
                return 0;
            case 0x12:
                _answer = [unit.Kind, (byte)(unit.IsRemovable ? 0x80 : 0), 5, 2, 31, 0, 0, 0, .. "DOTK    Test stick\x01     1.0 "u8];
                return 0;
        }

        // Any other command ends what was there to be asked.
        unit.Sense = default;
        if (unit.Attention is var (key, code))
        {
            unit.Attention = null;
            return Refuse(unit, key, code);
        }

        if (command[0] == 0x1B)
        {
            unit.IsStopped = (command[4] & 1) == 0;
            return 0;
        }

        if (unit.Medium is not { } medium)
            return Refuse(unit, 2, 0x3A);
        if (unit.IsStopped)
            return Refuse(unit, 2, 4, 2);
        if (unit.BusyFor > 0)
        {
            unit.BusyFor--;
            return Refuse(unit, 2, 4, 1);
        }

        if (_fault == Fault.Aborts)
            return Refuse(unit, 0xB, 0);
        switch (command[0])
        {
            case 0x00:
                return 0;
            case 0x1A:
                _answer = [3, 0, (byte)(medium.IsProtected ? 0x80 : 0), 0];
                return 0;
            case 0x25:
                _answer = new byte[8];
                BinaryPrimitives.WriteUInt32BigEndian(_answer, (uint)Math.Min(medium.Blocks - 1, uint.MaxValue));
                BinaryPrimitives.WriteUInt32BigEndian(_answer.AsSpan(4), (uint)medium.BlockBytes);
                return 0;
            case 0x9E when command[1] == 0x10:
                _answer = new byte[32];
                BinaryPrimitives.WriteUInt64BigEndian(_answer, medium.Blocks - 1);
                BinaryPrimitives.WriteUInt32BigEndian(_answer.AsSpan(8), (uint)medium.BlockBytes);
                return 0;
            case 0x35 when !unit.KnowsNoFlush:
                medium.Data.CopyTo(medium.Durable, 0);
                return 0;
            case 0x28 or 0x2A:
                return Move(unit, medium, BinaryPrimitives.ReadUInt32BigEndian(command.AsSpan(2)), BinaryPrimitives.ReadUInt16BigEndian(command.AsSpan(7)), command[0] == 0x2A);
            case 0x88 or 0x8A:
                return Move(unit, medium, BinaryPrimitives.ReadUInt64BigEndian(command.AsSpan(2)), BinaryPrimitives.ReadUInt32BigEndian(command.AsSpan(10)), command[0] == 0x8A);
            default:
                return Refuse(unit, 5, 0x20);
        }
    }

    private byte Move(SimulatedUnit unit, SimulatedMedium medium, ulong block, uint count, bool isWrite)
    {
        if (block >= medium.Blocks || count > medium.Blocks - block)
            return Refuse(unit, 5, 0x21);
        if (count * medium.BlockBytes != _expected)
            Mistakes.Add($"{count} blocks in {_expected} bytes");
        if (isWrite && medium.IsProtected)
            return Refuse(unit, 7, 0x27);
        var at = (int)((block - (medium.Blocks - (ulong)(medium.Data.Length / medium.BlockBytes))) * (ulong)medium.BlockBytes);
        if (isWrite)
        {
            _take = data =>
            {
                data.CopyTo(medium.Data, at);
                return 0;
            };
        }
        else
        {
            _answer = medium.Data[at..(at + _expected)];
        }

        return 0;
    }
}
