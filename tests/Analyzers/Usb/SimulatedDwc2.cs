using System.Buffers.Binary;
using DotOS.Abi;
using DotOS.Sdk.Testing;

namespace DotOS.Tests.Analyzers.Usb;

public enum Dwc2Fault
{
    None,

    /// <summary>Its reset never ends.</summary>
    NeverReady,

    /// <summary>A channel that is told to stop does not, until the controller is reset.</summary>
    ChannelHangs,
}

/// <summary>
/// The DWC2 controller of a Raspberry Pi (#132), written from the register names and meanings in Linux's and QEMU's sources and from USB 2.0, and not from
/// the driver. Its channels work a packet at a time. A fast hub's translator (chapter 11) takes the first half of a transaction and gives the
/// result for the second. Time is a frame counter, which goes on when the driver waits.
/// </summary>
internal sealed class SimulatedDwc2 : SimulatedController
{
    public const ulong BusOffset = 0xC000_0000;
    public const int Channels = 8;

    private const uint Connected = 1, ConnectionChange = 2, Enabled = 4, EnableChange = 8, OverCurrent = 16, OverCurrentChange = 32, PortReset = 1 << 8, Power = 1 << 12;
    private const uint Finished = 1, Halted = 2, Stalled = 8, Nak = 16, Ack = 32, NotYet = 64, TransactionError = 128, FrameOverrun = 512, ToggleError = 1024;

    private readonly HostMemory _memory;
    private readonly bool[] _hung = new bool[Channels];
    private readonly Dictionary<SimulatedUsbDevice, State> _states = [];
    private readonly Dictionary<(SimulatedUsbDevice Hub, uint Port, uint Endpoint), Result> _translators = [];
    private SimulatedUsbDevice? _device;
    private uint _port;
    private uint _frame;
    private uint _global;           // GINTSTS, what is kept of it
    private bool _wasReset;
    private int _lost;              // packets that a device got rid of and the driver never saw

    public SimulatedDwc2(HostMemory memory, uint hardware2 = 0x228D_DD50) : base(0x1000)
    {
        _memory = memory;
        Set(0x40, 0x4F54_280A);
        Set(0x48, hardware2);
        Set(0x4C, 0x0FF0_00E8);
        ResetState();
    }

    public Dwc2Fault Fault { get; set; }

    public int Resets { get; private set; }

    /// <summary>First halves that a hub got.</summary>
    public int Splits { get; private set; }

    /// <summary>Frames that go by unseen after the next first halves.</summary>
    public int LoseTime { get; set; }

    public Dictionary<(SimulatedUsbDevice Device, byte Endpoint), int> Errors { get; } = [];

    public int BusyChannels => Enumerable.Range(0, Channels).Count(i => (Get(At(i)) & 1u << 31) != 0);

    public uint AddressOf(SimulatedUsbDevice device) => StateOf(device).Address;

    public void PlugIn(SimulatedUsbDevice device) => Act(() =>
    {
        _device = device;
        Connect();
    });

    public void PullOut() => Act(() =>
    {
        _device = null;
        _port = _port & ~(Connected | Enabled) | ConnectionChange | ((_port & Enabled) != 0 ? EnableChange : 0);
        _global |= 1 << 29;
        Render();
    });

    /// <summary>Too much power is taken, and then no more.</summary>
    public void Overload() => Act(() =>
    {
        _port = _port & ~(Connected | Enabled | Power) | OverCurrent | OverCurrentChange;
        Render();
    });

    public void EndOverload() => Act(() =>
    {
        _port = _port & ~OverCurrent | OverCurrentChange;
        Render();
    });

    public override void Stir() => Act(Work);

    /// <summary>What the driver waits with: time goes by, and the line is a level.</summary>
    public Status Wait(ulong milliseconds)
    {
        var isUp = false;
        Act(() =>
        {
            // An interrupt that is there already comes at once.
            isUp = IsLineUp;
            if (isUp)
                return;
            var wantsFrames = (Get(0x18) & 1 << 3) != 0;
            _frame += wantsFrames ? 1u : 8u;
            _global |= 1 << 3;
            Work();
            isUp = IsLineUp;
        });
        return isUp ? Status.Ok : Interrupt.Wait(1);
    }

    protected override void Reading(int offset, int width)
    {
        if (offset == 0x408)
            Set(0x408, _frame & 0x3FFF);
    }

    protected override void Written(int offset, int width)
    {
        var value = Get(offset);
        switch (offset)
        {
            case 0x10:
                if ((value & 1) != 0)
                {
                    if (Fault == Dwc2Fault.NeverReady)
                        return;
                    ResetState();
                    Resets++;
                    _wasReset = true;
                }

                Set(0x10, 1u << 31);
                break;
            case 0x14:
                _global &= ~value;
                break;
            case 0x24 or 0x28 or 0x100:
                Require(_wasReset, "the FIFOs were set before a reset");
                break;
            case 0x440:
                WritePort(value);
                break;
            case >= 0x500 and < 0x500 + Channels * 0x20:
                WriteChannel((offset - 0x500) / 0x20, offset & 0x1C, value);
                break;
        }

        Render();
    }

    private void WritePort(uint value)
    {
        var before = _port;
        _port &= ~(value & (ConnectionChange | EnableChange | OverCurrentChange));
        if ((value & Enabled) != 0 && (before & Enabled) != 0)
            _port &= ~Enabled;
        _port = _port & ~Power | value & Power;
        if ((before & Power) == 0 && (value & Power) != 0)
            Connect();
        if ((value & PortReset) != 0)
        {
            Require((before & Connected) != 0, "a port with nothing on it was reset");
            _port = (_port | PortReset) & ~Enabled;
        }
        else if ((before & PortReset) != 0)
        {
            _port &= ~PortReset;
            if (_device is null || _device.FailsReset)
                return;
            _device.Reset();
            _states.Clear();
            _port = _port & ~(3u << 17) | Enabled | EnableChange | _device.Speed switch { SimulatedUsbDevice.Full => 1u, SimulatedUsbDevice.Low => 2u, _ => 0u } << 17;
        }
    }

    private void Connect()
    {
        if (_device is not null && (_port & Power) != 0)
            _port |= Connected | ConnectionChange;
        Render();
    }

    private void WriteChannel(int channel, int register, uint value)
    {
        var at = At(channel);
        switch (register)
        {
            case 0x08:
                Set(at + 8, _happened[channel] &= ~value);
                break;
            case 0x00 when (value & 1u << 30) != 0:
                if (_hung[channel] || Fault == Dwc2Fault.ChannelHangs)
                    _hung[channel] = true;
                else
                    Halt(channel, 0);
                break;
            case 0x00 when (value & 1u << 31) != 0:
                Require((Get(0x08) & 0x20) != 0, "a channel without DMA");
                Require((_port & Enabled) != 0 || _device is null, "a channel while the port is off");
                Check(channel);
                Run(channel);
                break;
        }
    }

    private readonly uint[] _happened = new uint[Channels];

    private void Halt(int channel, uint why)
    {
        Set(At(channel), Get(At(channel)) & 0x3FFF_FFFF);
        Set(At(channel) + 8, _happened[channel] |= why | Halted);
        Render();
    }

    private void Check(int channel)
    {
        var c = new Channel(this, channel);
        Require((c.DmaAddress & 3) == 0, "data at an odd address");
        Require(c.Packets != 0 && c.PacketBytes != 0, "a channel for nothing");
        Require(!c.IsIn || c.Bytes % c.PacketBytes == 0, "no whole packets are asked for");
        Require(c.IsIn || c.Bytes <= c.Packets * c.PacketBytes, "more than the packets hold");
        if (c.IsInterrupt)
        {
            Require(c.IsOdd == ((_frame + 1 & 1) != 0), "the wrong kind of frame");
            Require(c.Packets == 1 || c.Packets <= c.InOneFrame, "more than one frame's worth");
            _frame++;
        }
    }

    private void Work()
    {
        for (var i = 0; i < Channels; i++)
        {
            if ((Get(At(i)) & 1u << 31) != 0 && !_hung[i])
                Run(i);
        }

        Render();
    }

    private void Run(int channel)
    {
        if (_hung[channel])
            return;
        var c = new Channel(this, channel);
        if (c.IsSplit && c.IsSecondHalf)
        {
            RunSecondHalf(channel, c);
            return;
        }

        var device = Find(c.Address);
        if (device is null)
        {
            Halt(channel, TransactionError);
            return;
        }

        var hub = TranslatorOf(device, out var port);
        if (hub is not null || c.IsSplit)
        {
            RunFirstHalf(channel, c, device, hub, port);
            return;
        }

        Require(c.IsLow == (device.Speed == SimulatedUsbDevice.Low), "the wrong speed");
        while (true)
        {
            var result = Packet(c, device, out var bytes);
            _happened[channel] |= result & ~Finished;
            if (result == Finished)
            {
                _happened[channel] |= Ack;
                var packets = c.Packets - 1;
                var left = c.Bytes - bytes;
                Set(At(channel) + 0x10, Get(At(channel) + 0x10) & 0xE000_0000 | (uint)packets << 19 | (uint)left);
                Set(At(channel) + 0x14, (uint)c.DmaAddress + (uint)bytes);
                c = new Channel(this, channel) { IsSecond = !c.IsSecond };
                if (packets != 0 && !(c.IsIn && bytes < c.PacketBytes))
                    continue;
                Halt(channel, Finished);
                return;
            }

            if (result == Nak && !c.IsInterrupt)
            {
                // It goes on by itself. What it was at has to be known the next time, so the next packet's kind is kept.
                Set(At(channel) + 0x10, Get(At(channel) + 0x10) & ~(3u << 29) | c.PacketId << 29);
                Set(At(channel) + 8, _happened[channel]);
                return;
            }

            Halt(channel, result);
            return;
        }
    }

    // §11.17 to §11.20.
    private void RunFirstHalf(int channel, Channel c, SimulatedUsbDevice device, SimulatedUsbDevice? hub, uint port)
    {
        if (hub is null || !c.IsSplit)
        {
            Mistakes.Add(hub is null ? "a split for a device that needs none" : "no split for a slow device behind a fast hub");
            Halt(channel, TransactionError);
            return;
        }

        Require(c.HubAddress == StateOf(hub).Address && c.HubPort == port, "a split for another port");
        Require(c.Packets == 1, "a split of several packets");
        Splits++;
        if (c.IsInterrupt)
            Require((_frame & 7) <= 4, "a first half too late in the frame");
        var result = Packet(c, device, out var bytes);
        // What was read is only the driver's with the second half.
        _translators[KeyOf(c, hub)] = new Result(result, bytes, _frame);
        if (LoseTime != 0 && result == Finished)
            _lost++;
        _frame += (uint)LoseTime;
        LoseTime = 0;
        Halt(channel, Ack);
    }

    private static (SimulatedUsbDevice Hub, uint Port, uint Endpoint) KeyOf(Channel c, SimulatedUsbDevice hub) =>
        (hub, c.HubPort, c.Address << 8 | c.Endpoint | (c.IsControl ? 0u : c.IsIn ? 0x80u : 0));

    // It is the hub that answers, whatever has become of the device since.
    private void RunSecondHalf(int channel, Channel c)
    {
        if (Find(c.HubAddress) is not { } hub)
        {
            Halt(channel, TransactionError);
            return;
        }

        var key = KeyOf(c, hub);
        if (!_translators.TryGetValue(key, out var found))
        {
            Mistakes.Add("a second half without a first");
            Halt(channel, TransactionError);
            return;
        }

        var since = _frame - found.Frame & 0x3FFF;
        if (since < 2)
        {
            Require(!c.IsInterrupt, "a second half too soon");
            _frame++;
            Halt(channel, NotYet);
            return;
        }

        _translators.Remove(key);
        if (c.IsInterrupt && since > 6)
        {
            Halt(channel, NotYet);
            return;
        }

        if (found.What == Finished)
        {
            Require(c.IsIn || c.Bytes == 0, "a second half with data");
            Set(At(channel) + 0x10, Get(At(channel) + 0x10) & 0xE000_0000 | (uint)(c.IsIn ? c.Bytes - found.Bytes : 0));
        }

        Halt(channel, found.What);
    }

    // One packet, and how it ends.
    private uint Packet(Channel c, SimulatedUsbDevice device, out int bytes)
    {
        bytes = 0;
        var state = StateOf(device);
        var address = (byte)(c.Endpoint | (c.IsIn ? 0x80u : 0));
        if (Errors.TryGetValue((device, address), out var errors) && errors != 0)
        {
            Errors[(device, address)] = errors - 1;
            return TransactionError;
        }

        if (c.IsControl)
            return Control(c, device, state, out bytes);
        if (!device.IsConfigured || !device.Endpoints.TryGetValue(address, out var endpoint))
        {
            Mistakes.Add($"endpoint {address:x} is none");
            return TransactionError;
        }

        Require(c.PacketBytes == (endpoint.PacketBytes & 0x7FF), "the wrong packet size");
        if (endpoint.IsHalted)
            return Stalled;
        if (endpoint.IsSilent)
            return Nak;
        byte[]? message = null;
        if (c.IsIn && !state.Sending.TryGetValue(address, out message))
        {
            message = endpoint.Next();
            if (endpoint.IsHalted)
                return Stalled;
            if (message is null)
                return Nak;
        }

        if (c.PacketId != (endpoint.Sequence & 1) * 2)
        {
            if (_lost != 0 && c.IsIn)
            {
                _lost--;
                endpoint.Sequence++;
                return ToggleError;
            }

            Mistakes.Add($"endpoint {address:x}: the wrong toggle");
            return ToggleError;
        }

        endpoint.Sequence++;
        if (c.IsIn)
        {
            bytes = Math.Min(message!.Length, c.PacketBytes);
            message.AsSpan(0, bytes).CopyTo(_memory.At(c.DmaAddress - BusOffset, bytes));
            // The next transfer is another message, unless this one ends with a full packet and there is more.
            if (message.Length > bytes)
                state.Sending[address] = message[bytes..];
            else
                state.Sending.Remove(address);
            return Finished;
        }

        bytes = Math.Min(c.Bytes, c.PacketBytes);
        var data = _memory.At(c.DmaAddress - BusOffset, bytes).ToArray();
        if (endpoint.Sink is { } sink)
            return sink(data) || !endpoint.IsHalted ? Finished : Stalled;
        endpoint.Received.Add(data);
        return Finished;
    }

    // USB 2.0 §8.5.3.
    private uint Control(Channel c, SimulatedUsbDevice device, State state, out int bytes)
    {
        bytes = 0;
        Require(c.PacketBytes == device.PacketBytes || device.Speed == SimulatedUsbDevice.Full, "the wrong packet size");
        if (c.PacketId == 3)
        {
            state.Setup = BinaryPrimitives.ReadUInt64LittleEndian(_memory.At(c.DmaAddress - BusOffset, 8));
            state.Received.Clear();
            state.Answer = null;
            state.IsSecond = true;
            bytes = 8;
            Require(c is { IsIn: false, Bytes: 8 }, "a bad request");
            if ((byte)(state.Setup >> 8) == 5 && (byte)state.Setup == 0)
                Require(Reachable().Count(each => each.IsWaitingForAddress) == 1, "two devices are without an address");
            return Finished;
        }

        if (device.IsSilent)
            return Nak;
        var isIn = (state.Setup & 0x80) != 0;
        var length = (int)(state.Setup >> 48);
        var isStatus = length == 0 || c.IsIn != isIn;
        if (c.PacketId != (isStatus || state.IsSecond ? 2u : 0u))
        {
            Mistakes.Add("the wrong toggle in a request");
            return ToggleError;
        }

        if (!isStatus && !isIn)
        {
            bytes = Math.Min(c.Bytes, c.PacketBytes);
            state.Received.AddRange(_memory.At(c.DmaAddress - BusOffset, bytes).ToArray());
            state.IsSecond = !state.IsSecond;
            return Finished;
        }

        if ((byte)state.Setup == 0 && (byte)(state.Setup >> 8) == 5)
        {
            if (device.FailsAddress)
                return TransactionError;
            Require(isStatus && c.IsIn, "an address with data");
            state.Address = (uint)(state.Setup >> 16) & 0x7F;
            Require(state.Address != 0 && _states.Values.Count(each => each.Address == state.Address) == 1, "an address that is another's");
            device.IsWaitingForAddress = false;
            return Finished;
        }

        // Read once, and then served from what was said.
        if (state.Answer is null)
        {
            state.Answer = device.Stalls ? null : device.Answer(state.Setup, [.. state.Received]);
            if (state.Answer is null)
                return Stalled;
            if (isIn && state.Answer.Length > length)
                state.Answer = state.Answer[..length];
        }

        if (isStatus)
        {
            Require(c.IsIn == (length == 0 || !isIn) && c.Bytes == 0, "a bad end of a request");
            return Finished;
        }

        bytes = Math.Min(state.Answer.Length, device.PacketBytes);
        state.Answer.AsSpan(0, bytes).CopyTo(_memory.At(c.DmaAddress - BusOffset, bytes));
        state.Answer = state.Answer[bytes..];
        state.IsSecond = !state.IsSecond;
        return Finished;
    }

    private SimulatedUsbDevice? Find(uint address) =>
        Reachable().FirstOrDefault(each => address == 0 ? each.IsWaitingForAddress : !each.IsWaitingForAddress && StateOf(each).Address == address);

    private IEnumerable<SimulatedUsbDevice> Reachable()
    {
        return _device is null || (_port & Enabled) == 0 ? [] : All(_device);

        static IEnumerable<SimulatedUsbDevice> All(SimulatedUsbDevice device) => [device, .. device.Children.Values.SelectMany(All)];
    }

    private SimulatedUsbDevice? TranslatorOf(SimulatedUsbDevice device, out uint port)
    {
        port = 0;
        if (device.Speed is not (SimulatedUsbDevice.Low or SimulatedUsbDevice.Full))
            return null;
        for (var hub = HubOf(device, out var at); hub is not null; (device, hub) = (hub, HubOf(hub, out at)))
        {
            port = (uint)at;
            if (hub.Speed == SimulatedUsbDevice.High)
                return hub;
        }

        return null;
    }

    private SimulatedUsbDevice? HubOf(SimulatedUsbDevice device, out int port)
    {
        foreach (var hub in Reachable())
        {
            foreach (var (at, child) in hub.Children)
            {
                port = at;
                if (child == device)
                    return hub;
            }
        }

        port = 0;
        return null;
    }

    private State StateOf(SimulatedUsbDevice device)
    {
        if (!_states.TryGetValue(device, out var state))
            _states[device] = state = new State();
        if (device.IsWaitingForAddress)
            state.Address = 0;
        return state;
    }

    private void ResetState()
    {
        for (var at = 0; at < 0x1000; at += 4)
        {
            if (at is not (0x0C or 0x40 or 0x48 or 0x4C))
                Set(at, 0);
        }

        Set(0x10, 1u << 31);
        Array.Clear(_happened);
        Array.Clear(_hung);
        _port = 0;
        _global = 0;
        if (Fault == Dwc2Fault.ChannelHangs)
            Fault = Dwc2Fault.None;
        Render();
    }

    private void Render()
    {
        var channels = 0u;
        for (var i = 0; i < Channels; i++)
            channels |= (_happened[i] & Get(At(i) + 0x0C)) != 0 ? 1u << i : 0;
        Set(0x414, channels);
        Set(0x440, _port);
        var state = _global | ((Get(0x0C) & 1 << 29) != 0 ? 1u : 0) | (channels & Get(0x418)) switch { 0 => 0u, _ => 1u << 25 }
            | ((_port & (ConnectionChange | EnableChange | OverCurrentChange)) != 0 ? 1u << 24 : 0);
        Set(0x14, state);
        if (IsLineUp)
            Interrupt.Raise();
    }

    private bool IsLineUp => (Get(0x08) & 1) != 0 && (Get(0x14) & Get(0x18)) != 0;

    private static int At(int channel) => 0x500 + channel * 0x20;

    private void Require(bool condition, string mistake)
    {
        if (!condition)
            Mistakes.Add(mistake);
    }

    private uint Get(int at) => BinaryPrimitives.ReadUInt32LittleEndian(Bytes[at..]);

    private void Set(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Bytes[at..], value);

    private sealed record Result(uint What, int Bytes, uint Frame);

    private sealed class State
    {
        public uint Address;
        public ulong Setup;
        public byte[]? Answer;
        public bool IsSecond;
        public List<byte> Received { get; } = [];
        public Dictionary<byte, byte[]> Sending { get; } = [];
    }

    /// <summary>What a channel's registers say.</summary>
    private sealed class Channel
    {
        public Channel(SimulatedDwc2 owner, int channel)
        {
            var (character, split, size) = (owner.Get(At(channel)), owner.Get(At(channel) + 4), owner.Get(At(channel) + 0x10));
            DmaAddress = owner.Get(At(channel) + 0x14);
            PacketBytes = (int)(character & 0x7FF);
            Endpoint = character >> 11 & 0xF;
            IsIn = (character & 1 << 15) != 0;
            IsLow = (character & 1 << 17) != 0;
            IsControl = (character >> 18 & 3) == 0;
            IsInterrupt = (character >> 18 & 3) == 3;
            InOneFrame = (int)(character >> 20 & 3);
            Address = character >> 22 & 0x7F;
            IsOdd = (character & 1 << 29) != 0;
            HubPort = split & 0x7F;
            HubAddress = split >> 7 & 0x7F;
            IsSecondHalf = (split & 1 << 16) != 0;
            IsSplit = (split & 1u << 31) != 0;
            Bytes = (int)(size & 0x7FFFF);
            Packets = (int)(size >> 19 & 0x3FF);
            FirstId = size >> 29 & 3;
        }

        public ulong DmaAddress { get; }
        public int PacketBytes { get; }
        public uint Endpoint { get; }
        public bool IsIn { get; }
        public bool IsLow { get; }
        public bool IsControl { get; }
        public bool IsInterrupt { get; }
        public int InOneFrame { get; }
        public uint Address { get; }
        public bool IsOdd { get; }
        public uint HubPort { get; }
        public uint HubAddress { get; }
        public bool IsSecondHalf { get; }
        public bool IsSplit { get; }
        public int Bytes { get; }
        public int Packets { get; }

        private uint FirstId { get; }

        /// <summary>An odd number of packets went before.</summary>
        public bool IsSecond { get; init; }

        public uint PacketId => FirstId == 3 ? 3 : FirstId ^ (IsSecond ? 2u : 0);
    }
}
