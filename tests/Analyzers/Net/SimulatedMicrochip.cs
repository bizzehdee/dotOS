using System.Buffers.Binary;
using DotOS.Tests.Analyzers.Usb;

namespace DotOS.Tests.Analyzers.Net;

/// <summary>What is wrong with a chip.</summary>
[Flags]
public enum ChipFault
{
    None = 0,
    ResetHangs = 1,
    PhyResetHangs = 2,
    PhyIsBusy = 4,
    MemoryHangs = 8,
    PartsDoNotStop = 16,
}

/// <summary>
/// The LAN9514's network part, or the LAN7800 (#134), as Linux's drivers know them; there is no document to check it against. Everything is called on the
/// simulated controller's side, one call at a time.
/// </summary>
internal sealed class SimulatedMicrochip
{
    public const byte In = 0x81;
    public const byte Out = 0x02;

    private const int Packet = 512;

    private readonly bool _isGigabit;
    private readonly byte[]? _memory;
    private readonly Dictionary<uint, uint> _registers = [];
    private readonly uint[] _phy = new uint[32];
    private readonly List<byte> _part = [];
    private bool _hasLostLink;

    /// <param name="memory">What is in the memory beside the chip; null when there is none.</param>
    public SimulatedMicrochip(bool isGigabit, byte[]? memory = null)
    {
        _isGigabit = isGigabit;
        _memory = memory;
        Device = new SimulatedUsbDevice(0x0424, (ushort)(isGigabit ? 0x7800 : 0xEC00), SimulatedUsbDevice.High, 64)
        {
            Configuration = [9, 2, 39, 0, 1, 1, 0, 0xE0, 1, 9, 4, 0, 0, 3, 0xFF, 0, 0xFF, 0, 7, 5, In, 2, 0, 2, 0, 7, 5, Out, 2, 0, 2, 0, 7, 5, 0x83, 3, 16, 0, 4],
            OnRequest = Answer,
        };
        Device.Endpoints[In] = new SimulatedEndpoint(Packet);
        Device.Endpoints[Out] = new SimulatedEndpoint(Packet) { Sink = Take };
        Device.Endpoints[0x83] = new SimulatedEndpoint(16);
        Reset();
        Partner(1000);
    }

    public SimulatedUsbDevice Device { get; }

    public ChipFault Fault { get; set; }

    /// <summary>The requests for its registers go wrong so many times.</summary>
    public int FailedRequests { get; set; }

    public int Resets { get; private set; }

    public List<byte[]> Sent { get; } = [];

    public List<string> Mistakes { get; } = [];

    /// <summary>The address that it listens to.</summary>
    public ulong Address => _isGigabit
        ? (this[0x400] >> 31 == 1 && this[0x404] == this[0x11C] && (this[0x400] & 0xFFFF) == this[0x118] ? this[0x404] | (ulong)(this[0x400] & 0xFFFF) << 32 : 0)
        : this[0x108] | (ulong)this[0x104] << 32;

    /// <summary>What its sender and receiver are set to: megabits, full duplex, and pauses both ways.</summary>
    public (int Megabits, bool IsFull, bool HasPause) Speed => _isGigabit
        ? ((this[0x100] >> 1 & 3) switch { 2 => 1000, 1 => 100, _ => 10 }, (this[0x100] & 8) != 0, this[0x10C] == 0x6000_FFFF && this[0xD0] == 0x211)
        : (0, (this[0x100] & 0x0010_0000) != 0, this[0x11C] == 0xFFFF_0002);

    public bool IsReceiving => _isGigabit ? (this[0x104] & 1) != 0 && this[0xC0] >> 31 != 0 : (this[0x100] & 4) != 0;

    public bool IsSending => _isGigabit ? (this[0x108] & 1) != 0 && this[0xC4] >> 31 != 0 : (this[0x100] & 8) != 0 && (this[0x10] & 4) != 0;

    private uint this[uint register]
    {
        get => _registers.GetValueOrDefault(register);
        set => _registers[register] = value;
    }

    /// <summary>What is at the other end of the cable; 0 for nothing.</summary>
    public void Partner(int megabits, bool isFull = true, bool hasPause = true)
    {
        _hasLostLink |= megabits == 0;
        _phy[1] = megabits == 0 ? 0u : 0x24;
        _phy[10] = megabits == 1000 ? 0x800u : 0;
        _phy[5] = (megabits >= 100 ? isFull ? 0x1E0u : 0xA0 : isFull ? 0x60u : 0x20) | (hasPause ? 0x400u : 0);
    }

    public void Arrive(params byte[][] frames)
    {
        if (!IsReceiving || _phy[1] == 0)
            return;
        foreach (var part in frames.Chunk(9))
            Transfer(Block(part));
    }

    /// <summary>As it is, whatever is in it.</summary>
    public void Transfer(byte[] block)
    {
        Device.Endpoints[In].ToSend.Enqueue(block);
        if (block.Length % Packet == 0)
            Device.Endpoints[In].ToSend.Enqueue([]);
    }

    public byte[] Block(byte[][] frames, bool isDamaged = false)
    {
        var block = new List<byte>();
        foreach (var frame in frames)
        {
            var length = (uint)frame.Length + 4;
            while (block.Count % 4 != 0)
                block.Add(0xEE);
            if (_isGigabit)
                block.AddRange([.. BitConverter.GetBytes(length | (isDamaged ? 1u << 22 : 0)), 0, 0, 0, 0, 0, 0]);
            else
                block.AddRange([.. BitConverter.GetBytes(length << 16 | (isDamaged ? 1u << 15 : 0)), 0, 0]);
            block.AddRange(frame);
            block.AddRange([0xC5, 0xC5, 0xC5, 0xC5]);
        }

        return [.. block];
    }

    private void Require(bool isRight, string what)
    {
        if (!isRight)
            Mistakes.Add(what);
    }

    private void Reset()
    {
        _registers.Clear();
        _part.Clear();
        Device.Endpoints[In].ToSend.Clear();
        _phy[0] = 0x3100;
        // The MAC of the big one finds out the speed for itself until it is told not to.
        this[0x100] = _isGigabit ? 0x1800u : 0x0004_0000;
        this[0x14] = _isGigabit ? 0x80u : 0;
    }

    private byte[]? Answer(ulong setup, byte[] data)
    {
        var register = (uint)(setup >> 32 & 0xFFFF);
        if ((setup >> 16 & 0xFFFF) != 0 || (setup >> 48) != 4 || register % 4 != 0)
            Mistakes.Add($"a wrong request {setup:x}");
        if (FailedRequests > 0)
        {
            FailedRequests--;
            return null;
        }

        switch (setup & 0xFFFF)
        {
            case 0xA1C0:
                return BitConverter.GetBytes(this[register]);
            case 0xA040 when data.Length == 4:
                Write(register, BinaryPrimitives.ReadUInt32LittleEndian(data));
                return [];
            default:
                Mistakes.Add($"an unknown request {setup:x}");
                return null;
        }
    }

    private void Write(uint register, uint value)
    {
        var (hardware, resetBit) = _isGigabit ? (0x10u, 2u) : (0x14u, 8u);
        var (access, phyData) = _isGigabit ? (0x120u, 0x124u) : (0x114u, 0x118u);
        var memory = _isGigabit ? 0x40u : 0x30;
        if (register == hardware && (value & resetBit) != 0)
        {
            Reset();
            Resets++;
            this[hardware] = Fault.HasFlag(ChipFault.ResetHangs) ? resetBit : 0;
        }
        else if (register == access)
        {
            Require((this[access] & 1) == 0 && value >> 11 == 1 && (value & 0x3C) == 0 && (value & 1) == 1, $"a wrong request for the PHY: {value:x}");
            UsePhy((int)(value >> 6 & 31), (value & 2) != 0, phyData);
            this[access] = value & ~1u | (Fault.HasFlag(ChipFault.PhyIsBusy) ? 1u : 0);
        }
        else if (register == memory)
        {
            Require(value >> 9 == 1u << 22, $"a wrong request for the memory: {value:x}");
            this[memory] = Fault.HasFlag(ChipFault.MemoryHangs) ? value : _memory is null ? 0x400u : 0;
            this[memory + 4] = _memory is { } bytes && (value & 0x1FF) < bytes.Length ? bytes[value & 0x1FF] : 0xFFu;
        }
        else
        {
            if (_isGigabit)
                value = WriteGigabit(register, value);
            this[register] = value;
        }
    }

    private uint WriteGigabit(uint register, uint value)
    {
        switch (register)
        {
            case 0x14 when (value & 0x10) != 0:
                _phy[0] = 0x3100;
                return value & ~0x10u | 0x80;
            case 0x100:
                Require((this[0x104] & 1) == 0 && (this[0x108] & 1) == 0, "another speed while something goes through");
                return value;
            case 0x104 or 0x108:
                return Stop(this[register], value, 1, 2);
            case 0xC0 or 0xC4:
                Require((value & 1u << 30) == 0 || this[register] >> 31 == 0, "a queue is emptied while it is on");
                return Stop(this[register], value & ~(1u << 30), 1u << 31, 1 << 20);
            case 0xC8 or 0xCC:
                Require(this[0xC0] >> 31 == 0 && this[0xC4] >> 31 == 0 && value == 23, "a wrong size of a queue");
                return value;
            default:
                return value;
        }

        // It says when it has stopped.
        uint Stop(uint old, uint now, uint on, uint isOff) =>
            (now & on) != 0 ? now & ~isOff : (old & on) != 0 && !Fault.HasFlag(ChipFault.PartsDoNotStop) ? now | isOff : now;
    }

    private void UsePhy(int register, bool isWrite, uint data)
    {
        if (!isWrite)
        {
            this[data] = _phy[register];
            // A loss of the link stays until it was read.
            if (register == 1 && _hasLostLink)
            {
                this[data] &= ~4u;
                _hasLostLink = false;
            }

            return;
        }

        var value = this[data];
        Require(register is 0 or 4 || (register == 9 && _isGigabit), $"a write to the PHY's register {register}");
        _phy[register] = register == 0 ? value & (Fault.HasFlag(ChipFault.PhyResetHangs) ? 0xFFFFu : 0x7DFF) : value;
        if (register == 0 && (value & 0x200) != 0)
            Require((value & 0x1000) != 0 && _phy[4] == 0x5E1 && (!_isGigabit || _phy[9] == 0x200), "a wrong offer to the other end");
    }

    private bool Take(byte[] data)
    {
        _part.AddRange(data);
        if (data.Length != 0 && data.Length % Packet == 0)
            return true;
        byte[] all = [.. _part];
        _part.Clear();
        Require(IsSending, "a frame while it is off");
        if (all.Length < 8 + 14)
        {
            Mistakes.Add("a frame that is too short");
            return true;
        }

        var (first, second) = (BinaryPrimitives.ReadUInt32LittleEndian(all), BinaryPrimitives.ReadUInt32LittleEndian(all.AsSpan(4)));
        var length = (uint)all.Length - 8;
        Require(_isGigabit ? (first, second) == (length | 1u << 22, 0u) : (first, second) == (length | 0x3000, length), $"a wrong head: {first:x}, {second:x}");
        Sent.Add(all[8..]);
        return true;
    }
}
