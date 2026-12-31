using System.Buffers.Binary;
using DotOS.Sdk.Testing;

namespace DotOS.Tests.Analyzers.Net;

public enum E1000eFault
{
    None,

    /// <summary>Keeps what it is to send.</summary>
    Hangs,

    /// <summary>Says that a frame is longer than its buffer.</summary>
    TooLong,

    /// <summary>Uses a second buffer for a frame.</summary>
    InPieces,
}

/// <summary>A frame as the card got it; the checksum's places are -1 when it was not asked for one.</summary>
internal sealed record E1000eSent(byte[] Bytes, int ChecksumStart, int ChecksumAt, bool IsTcp);

/// <summary>
/// An Intel 82574 (#87), written from research/index.md and not from the driver. It acts at once, on the thread that writes a register, and throws
/// when the driver breaks a rule or does what the errata warn of.
/// </summary>
internal sealed class SimulatedE1000e : HostRegisterBlock
{
    public const ulong Address = 0x5634_1200_5452;

    private const int Control = 0x0000, State = 0x0008, Eeprom = 0x0010, Phy = 0x0020, Cause = 0x00C0, MaskSet = 0x00D0, MaskClear = 0x00D8;
    private const int ReceiveControl = 0x0100, SendControl = 0x0400, Ownership = 0x0F00, Receiving = 0x2800, Sending = 0x3800, Filter = 0x5008;
    private const int Tail = 0x18, Head = 0x10;

    private readonly HostMemory _memory;
    private readonly Queue<(byte[] Bytes, uint State)> _arriving = [];
    private readonly List<byte> _frame = [];
    private uint _cause;
    private uint _mask;
    private bool _isUp = true;
    private (int Start, int At, bool IsTcp) _place;

    public SimulatedE1000e(HostMemory memory) : base(0x20000)
    {
        _memory = memory;
        // As another driver may have left it: receiving into memory that is not ours, and the PHY asleep.
        Set(ReceiveControl, 1 << 1);
        ResetRegisters();
    }

    public HostIrq Interrupt { get; } = new();

    public List<E1000eSent> Sent { get; } = [];

    public E1000eFault Fault { get; set; }

    public ushort PhyControl { get; set; } = 0x1940;

    public bool MayUseMemory { get; set; }

    public ulong OwnAddress { get; init; } = Address;

    /// <summary>It never comes out of a reset.</summary>
    public bool IsStuck { get; set; }

    public int Resets { get; private set; }

    /// <summary>The bits for what the card found of the next frames that arrive.</summary>
    public uint Found { get; set; }

    public int Waiting => _arriving.Count;

    public bool IsReceiving => (Get(ReceiveControl) & 2) != 0;

    public uint Register(int at) => Get(at);

    public void Arrive(params byte[][] frames) => Act(() =>
    {
        foreach (var frame in frames)
            _arriving.Enqueue((frame, Found));
        Fill();
    });

    public void SetLink(bool isUp) => Act(() =>
    {
        _isUp = isUp;
        Raise(1 << 2);
        Transmit();
    });

    /// <summary>Sends what it kept.</summary>
    public void GoOn() => Act(() =>
    {
        Fault = E1000eFault.None;
        Transmit();
    });

    protected override void Reading(int offset, int width)
    {
        Require(width == 4, "a register was not read whole");
        switch (offset)
        {
            case State:
                Set(State, (_isUp ? 2u : 0) | 2 << 6 | ((Get(Control) & 1 << 2) == 0 ? 1u << 19 : 0));
                break;
            case Cause:
                Require(_mask == 0, "the cause was read while interrupts are enabled (erratum 12)");
                Set(Cause, _cause);
                _cause = 0;
                break;
            case MaskSet:
                Set(MaskSet, _mask);
                break;
        }
    }

    protected override void Written(int offset, int width)
    {
        Require(width == 4, "a register was not written whole");
        var value = Get(offset);
        switch (offset)
        {
            case Control when (value & 1 << 26) != 0:
                Require((Get(Ownership) & 1 << 5) != 0, "reset while the firmware may use the PHY");
                Resets++;
                if (!IsStuck)
                    ResetRegisters();
                break;
            case MaskSet:
                _mask |= value;
                if ((_cause & _mask) != 0)
                    Interrupt.Raise();
                break;
            case MaskClear:
                _mask &= ~value;
                break;
            case Phy:
                Require((Get(Ownership) & 1 << 5) != 0 && (value >> 16 & 0x3FF) == 1 << 5, "the PHY was not owned, or not asked for its first register");
                if ((value & 1 << 26) != 0)
                    PhyControl = (ushort)value;
                Set(Phy, (value & 0xFFFF_0000) | PhyControl | 1 << 28);
                break;
            case ReceiveControl:
                Require((value & 2) != 0, "receiving was turned off (erratum 18)");
                Require((Get(Filter) & 1 << 15) != 0 && (value & (3 << 16 | 1 << 25 | 1 << 5)) == 0, "the buffers or descriptors are of another kind");
                break;
            case Receiving + Tail when value != 0:
                Require(IsReceiving, "buffers for a ring that is not enabled");
                Fill();
                break;
            case Sending + Tail when value != 0 || (Get(SendControl) & 2) != 0:
                Transmit();
                break;
        }
    }

    private static void Require(bool isTrue, string what)
    {
        if (!isTrue)
            throw new InvalidOperationException(what);
    }

    private uint Get(int at) => BinaryPrimitives.ReadUInt32LittleEndian(Bytes[at..]);

    private void Set(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Bytes[at..], value);

    /// <summary>The machine sleeps (#109).</summary>
    public void LosePower() => ResetRegisters();

    private void ResetRegisters()
    {
        Bytes.Clear();
        _cause = _mask = 0;
        _place = default;
        _frame.Clear();
        _arriving.Clear();
        Set(Control, 1u << 29);
        Set(0x0018, 1u << 23);
        Set(Eeprom, 1 << 9);
        Set(0x5400, (uint)OwnAddress);
        Set(0x5404, (uint)(OwnAddress >> 32) | (OwnAddress == 0 ? 0 : 1u << 31));
    }

    private void Raise(uint cause)
    {
        _cause |= cause;
        if ((_cause & _mask) != 0)
            Interrupt.Raise();
    }

    private Span<byte> Descriptor(int ring, uint index)
    {
        Require(MayUseMemory, "the card may not use memory yet");
        return _memory.At(Get(ring) | (ulong)Get(ring + 4) << 32, (int)Get(ring + 8)).Slice((int)index * 16, 16);
    }

    private uint Next(int ring, uint index) => (index + 1) % (Get(ring + 8) / 16);

    private void Fill()
    {
        while (_arriving.Count != 0 && IsReceiving && Get(Receiving + Head) != Get(Receiving + Tail))
        {
            var (bytes, found) = _arriving.Dequeue();
            var head = Get(Receiving + Head);
            var descriptor = Descriptor(Receiving, head);
            Require(BinaryPrimitives.ReadUInt64LittleEndian(descriptor[8..]) == 0, "a buffer was given that says it is full");
            bytes.CopyTo(_memory.At(BinaryPrimitives.ReadUInt64LittleEndian(descriptor), 2048));
            BinaryPrimitives.WriteUInt32LittleEndian(descriptor[12..], (uint)(Fault == E1000eFault.TooLong ? 2049 : bytes.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(descriptor[8..], found | (Fault == E1000eFault.InPieces ? 1u : 3u));
            Set(Receiving + Head, Next(Receiving, head));
            Raise(1 << 7);
        }
    }

    private void Transmit()
    {
        Require(Get(Sending + 0x28) == Get(0x3900 + 0x28) && (Get(Sending + 0x28) & 1 << 22) != 0 && (Get(0x3840) & 1 << 26) != 0, "the rings for sending are not set as they have to be");
        while (Fault != E1000eFault.Hangs && _isUp && (Get(SendControl) & 2) != 0 && Get(Sending + Head) != Get(Sending + Tail))
        {
            var head = Get(Sending + Head);
            var descriptor = Descriptor(Sending, head);
            var address = BinaryPrimitives.ReadUInt64LittleEndian(descriptor);
            var command = BinaryPrimitives.ReadUInt32LittleEndian(descriptor[8..]);
            var options = BinaryPrimitives.ReadUInt32LittleEndian(descriptor[12..]);
            Require((command & 1 << 29) != 0 && (options & 1) == 0 && (command & 1 << 26) == 0, "an old descriptor, one that is done, or a frame to be cut");
            Set(Sending + Head, Next(Sending, head));
            if ((command & 0xF << 20) == 0)
            {
                _place = ((int)(address >> 32 & 0xFF), (int)(address >> 40 & 0xFF), (command & 1 << 24) != 0);
                continue;
            }

            Require((command & 0xF << 20) == 1 << 20 && (command & 1 << 25) != 0, "no descriptor of a frame with a CRC");
            _frame.AddRange(_memory.At(address, (int)(command & 0xF_FFFF)));
            if ((command & 1 << 24) != 0)
            {
                Sent.Add((options & 1 << 9) != 0 ? new E1000eSent([.. _frame], _place.Start, _place.At, _place.IsTcp) : new E1000eSent([.. _frame], -1, -1, false));
                _frame.Clear();
            }

            if ((command & 1 << 27) != 0)
            {
                descriptor[12] |= 1;
                Raise(1 << 0);
            }
        }
    }
}
