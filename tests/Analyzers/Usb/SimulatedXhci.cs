using System.Buffers.Binary;
using DotKernel.Sdk.Testing;

namespace DotKernel.Tests.Analyzers.Usb;

public enum XhciFault
{
    None,

    /// <summary>Its reset never ends.</summary>
    NeverReady,

    /// <summary>Takes commands and never finishes them.</summary>
    CommandsHang,

    /// <summary>Completes a command it was not given.</summary>
    WrongCommand,

    /// <summary>Gives a device a slot that does not exist.</summary>
    WrongSlot,

    /// <summary>Reports a port's change in its register only.</summary>
    NoPortEvents,
}

public enum FirmwareManners
{
    Absent,
    LetsGo,
    LetsGoLate,
    NeverLetsGo,
}

/// <summary>What is plugged into a port.</summary>
internal sealed class SimulatedUsbDevice(ushort vendor, ushort product, uint speed, int packetBytes)
{
    public const uint Full = 1;
    public const uint Low = 2;
    public const uint High = 3;
    public const uint Super = 4;

    public uint Speed { get; } = speed;

    /// <summary>The most its default endpoint takes at once.</summary>
    public int PacketBytes { get; } = packetBytes;

    /// <summary>Its port cannot be reset.</summary>
    public bool FailsReset { get; set; }

    /// <summary>Does not take an address.</summary>
    public bool FailsAddress { get; set; }

    /// <summary>The controller never says how its address went.</summary>
    public bool HangsAddress { get; set; }

    /// <summary>Never answers a request.</summary>
    public bool IsSilent { get; set; }

    /// <summary>Refuses every request.</summary>
    public bool Stalls { get; set; }

    public byte[] Descriptor { get; set; } =
    [
        18, 1, 0x00, 0x02, 0, 0, 0, (byte)(speed == Super ? 9 : packetBytes), (byte)vendor, (byte)(vendor >> 8), (byte)product, (byte)(product >> 8), 0, 1, 0, 0, 0, 1,
    ];
}

/// <summary>
/// An xHCI controller (#81), written from the xHCI 1.2c specification and not from the driver: registers, extended capabilities, ports, a
/// command ring, an event ring and default endpoints. It acts at once, on the thread that rings a doorbell; what the driver does wrong goes to
/// <see cref="Mistakes"/>. Ports 1 to 4 are USB 2, 5 to 8 USB 3.
/// </summary>
internal sealed class SimulatedXhci : HostRegisterBlock
{
    public const int Ports = 8;
    public const int Scratchpads = 3;

    private const int Operational = 0x40;
    private const int PortsAt = Operational + 0x400;
    private const int Runtime = 0x1000;
    private const int Interrupter = Runtime + 0x20;
    private const int Doorbells = 0x2000;
    private const int Extended = 0x3000;
    private const int Slots = 40;
    private const uint Usb3SlotType = 5;            // so a driver that ignores it is found out

    private const uint AllChanges = 0x7F << 17;
    private const uint ConnectionChange = 1 << 17;
    private const uint ResetChange = 1 << 21;
    private const uint WarmResetChange = 1 << 19;

    private readonly HostMemory _memory;
    private readonly int _contextBytes;
    private readonly FirmwareManners _firmware;
    private readonly Port[] _ports = [.. Enumerable.Range(1, Ports).Select(n => new Port(n > 4))];
    private readonly Slot?[] _slots = new Slot?[Slots + 1];
    private int _looks;
    private bool _isRunning;
    private uint _pending;                          // USBSTS.EINT
    private ulong _command;
    private uint _commandCycle;
    private ulong _contexts;
    private uint _enabledSlots;
    private ulong _segment;
    private uint _segmentEntries;
    private uint _enqueue;
    private uint _eventCycle;
    private ulong _dequeue;
    private uint _management;                       // IMAN.IE

    public SimulatedXhci(HostMemory memory, bool largeContexts = false, bool has64Bits = true, FirmwareManners firmware = FirmwareManners.Absent) : base(0x4000)
    {
        _memory = memory;
        _contextBytes = largeContexts ? 64 : 32;
        _firmware = firmware;
        Set(0x00, 0x0120_0000 | Operational);
        Set(0x04, Ports << 24 | 1 << 8 | Slots);
        Set(0x08, (uint)Scratchpads << 27);
        Set(0x10, (has64Bits ? 1u : 0) | (largeContexts ? 1u << 2 : 0) | Extended / 4 << 16);
        Set(0x14, Doorbells);
        Set(0x18, Runtime);
        Set(Operational + 0x08, 1);
        // An unknown one, the firmware's, USB 2 and USB 3.
        Set(Extended, 0xC0 | 4 << 8);
        Set(Extended + 0x10, (firmware == FirmwareManners.Absent ? 0xC1u : 1 | 1 << 16) | 8 << 8);
        Set(Extended + 0x14, firmware == FirmwareManners.Absent ? 0 : 1 | 1 << 4 | 7u << 13);
        Protocol(0x30, 2, 1, 0, 8);
        Protocol(0x50, 3, 5, Usb3SlotType, 0);
        ResetState();
        Render();

        void Protocol(int at, uint major, uint first, uint slotType, uint next)
        {
            Set(Extended + at, 2 | next << 8 | major << 24);
            Set(Extended + at + 4, 0x2042_5355);
            Set(Extended + at + 8, first | 4 << 8);
            Set(Extended + at + 12, slotType);
        }
    }

    public HostIrq Interrupt { get; } = new();

    public XhciFault Fault { get; set; }

    /// <summary>What the driver did that the specification does not allow.</summary>
    public List<string> Mistakes { get; } = [];

    /// <summary>How often it was set running.</summary>
    public int Starts { get; private set; }

    public bool IsRunning => _isRunning;

    public int EnabledSlots => _slots.Count(slot => slot is not null);

    /// <summary>The firmware's interrupts that are still on.</summary>
    public uint FirmwareInterrupts => Get(Extended + 0x14) & 0xE011;

    public bool IsFirmwares => (Get(Extended + 0x10) & 1 << 16) != 0;

    public void PlugIn(int port, SimulatedUsbDevice device) => Act(() =>
    {
        var at = _ports[port - 1];
        at.Device = device;
        at.IsEnabled = at.IsUsb3;
        Change(port, ConnectionChange);
        Render();
    });

    public void PullOut(int port) => Act(() =>
    {
        Remove(port);
        Render();
    });

    /// <summary>The link breaks down: the port is off and the device is still there.</summary>
    public void TurnOff(int port) => Act(() =>
    {
        _ports[port - 1].IsEnabled = false;
        Change(port, 1 << 18);
        Render();
    });

    /// <summary>The next such port gets its device pulled out by the command, before it does anything.</summary>
    public (uint Type, int Port)? PullOutAt { get; set; }

    /// <summary>A host system error (§4.10.2.6).</summary>
    public void Fail() => Act(() =>
    {
        _isRunning = false;
        _pending |= 1 << 2;
        Render();
    });

    /// <summary>Any event at all.</summary>
    public void Send(ulong parameter, uint status, uint control) => Act(() =>
    {
        Event(parameter, status, control);
        Render();
    });

    protected override void Reading(int offset, int width)
    {
        // Only the firmware's semaphores are said to take bytes (§7.1.1). QEMU answers other odd ones with nothing.
        Require(width == 4 || offset / 4 == (Extended + 0x10) / 4, "a register was read in part");
        if (offset == Extended + 0x12 && _firmware == FirmwareManners.LetsGoLate && (Get(Extended + 0x10) & 1 << 24) != 0 && ++_looks == 20)
            Set(Extended + 0x10, Get(Extended + 0x10) & ~(1u << 16));
    }

    protected override void Written(int offset, int width)
    {
        var at = offset & ~3;
        var value = Get(at);
        switch (at)
        {
            case Operational:
                if ((value & 2) != 0)
                    Reset();
                else
                    Run((value & 1) != 0);
                break;
            case Operational + 0x04:
                _pending &= ~(value & 0x41C);
                break;
            case Operational + 0x18:
                Halted("CRCR");
                (_command, _commandCycle) = (value & ~0x3FU, value & 1);
                break;
            case Operational + 0x18 + 4:
                Halted("CRCR");
                _command = _command & uint.MaxValue | (ulong)value << 32;
                break;
            case Operational + 0x30 + 4:
                Halted("DCBAAP");
                _contexts = Get64(at - 4);
                Require((_contexts & 0x3F) == 0, "the context array is not aligned");
                break;
            case Operational + 0x38:
                Halted("CONFIG");
                Require(value is > 0 and <= Slots, "more slots than there are");
                _enabledSlots = value;
                break;
            case Interrupter:
                _management = value & 2;
                break;
            case Interrupter + 0x10 + 4:
                Halted("ERSTBA");
                var table = _memory.At(Get64(at - 4), 16);
                Require(Get(Interrupter + 0x08) == 1, "not one segment");
                _segment = BinaryPrimitives.ReadUInt64LittleEndian(table);
                _segmentEntries = BinaryPrimitives.ReadUInt32LittleEndian(table[8..]);
                Require(_segmentEntries is >= 16 and <= 4096 && (_segment & 0x3F) == 0, "a bad segment");
                Require(_dequeue == _segment, "the dequeue pointer was not set first");
                _enqueue = 0;
                _eventCycle = 1;
                break;
            case Interrupter + 0x18 + 4:
                _dequeue = Get64(at - 4) & ~0xFUL;
                break;
            case >= PortsAt and < PortsAt + Ports * 16 when (at & 0xF) == 0:
                WritePort((at - PortsAt) / 16 + 1, value);
                break;
            case Doorbells:
                Require(_isRunning, "a doorbell while it is stopped");
                RunCommands();
                break;
            case > Doorbells and <= Doorbells + Slots * 4:
                Transfer((at - Doorbells) / 4, value);
                break;
        }

        Render();
    }

    private void Halted(string register) => Require(!_isRunning, register + " was written while it runs");

    private void Reset()
    {
        Require(!_isRunning, "it was reset while it runs");
        ResetState();
        foreach (var port in _ports)
        {
            port.IsEnabled = port.IsUsb3 && port.Device is not null;
            port.Changes = port.Device is null ? 0 : ConnectionChange;
        }
    }

    private void ResetState()
    {
        Array.Clear(_slots);
        _pending = 0;
        _command = _contexts = _segment = _dequeue = 0;
        _enabledSlots = _segmentEntries = 0;
    }

    private void Run(bool isOn)
    {
        if (isOn && !_isRunning)
        {
            Require(!IsFirmwares, "it is still the firmware's");
            Require(_command != 0 && _contexts != 0 && _segment != 0 && _enabledSlots != 0, "it was not set up");
            var list = Qword(_contexts);
            for (var i = 0; i < Scratchpads; i++)
                _memory.At(Qword(list + (ulong)i * 8), 4096).Fill(0xA5);
            Starts++;
            _isRunning = true;
            for (var port = 1; port <= Ports; port++)
            {
                if (_ports[port - 1].Changes != 0)
                    PortEvent(port);
            }
        }

        _isRunning = isOn;
    }

    // Everything that software sees of the state.
    private void Render()
    {
        var hangs = Fault == XhciFault.NeverReady && _pending == 0 && (Get(Operational) & 2) != 0;
        Set(Operational, hangs ? 2 : (Get(Operational) & 4) | (_isRunning ? 1u : 0));
        Set(Operational + 0x04, (_isRunning ? 0u : 1) | _pending);
        Set(Operational + 0x18, 0);                 // reads as nothing (§5.4.5)
        Set(Interrupter, _management);
        for (var i = 0; i < Ports; i++)
        {
            var port = _ports[i];
            var link = port.IsStuck ? 6u : port.Device is null ? 5u : port.IsEnabled ? 0u : 7u;
            Set(PortsAt + i * 16, (port.Device is null || port.IsStuck ? 0 : 1u) | (port.IsEnabled ? 2u : 0) | link << 5 | (port.IsPowered ? 1u << 9 : 0)
                | (port.Device is not null && port.IsEnabled ? port.Device.Speed << 10 : 0) | port.Changes);
        }

        // The operating system's byte takes the firmware's away, when that is well behaved.
        if (_firmware == FirmwareManners.LetsGo && (Get(Extended + 0x10) & 1 << 24) != 0)
            Set(Extended + 0x10, Get(Extended + 0x10) & ~(1u << 16));
    }

    /// <summary>A USB 3 port whose link did not come up: only a warm reset helps, or not even that.</summary>
    public void PlugInStuck(int port, SimulatedUsbDevice device) => Act(() =>
    {
        _ports[port - 1].Device = device;
        _ports[port - 1].IsStuck = true;
        Change(port, 1 << 22);
        Render();
    });

    /// <summary>Whether its ports have power from the start.</summary>
    public void CutPower() => Act(() =>
    {
        foreach (var port in _ports)
            port.IsPowered = false;
        Render();
    });

    public bool HasPower => _ports.All(port => port.IsPowered);

    private void WritePort(int number, uint value)
    {
        var port = _ports[number - 1];
        Require(_isRunning, "a port was written while it is stopped");
        port.Changes &= ~(value & AllChanges);
        port.IsPowered = (value & 1 << 9) != 0;
        Require(port.IsPowered, "a port lost its power");
        if ((value & 2) != 0)
        {
            Mistakes.Add("a port was turned off");
            port.IsEnabled = false;
        }

        var isWarm = port.IsUsb3 && (value & 1u << 31) != 0;
        if (((value & 1 << 4) == 0 && !isWarm) || port.Device is null)
            return;
        var isDone = !port.Device.FailsReset;
        port.IsStuck &= !isWarm || !isDone;
        port.IsEnabled = isDone && !port.IsStuck;
        Change(number, ResetChange | (isWarm ? WarmResetChange : 0));
    }

    private void Remove(int number)
    {
        var port = _ports[number - 1];
        port.Device = null;
        port.IsEnabled = port.IsStuck = false;
        Change(number, ConnectionChange);
    }

    // An event tells of the first change only, until all are acknowledged (§4.19.2).
    private void Change(int number, uint changes)
    {
        var port = _ports[number - 1];
        var isNew = port.Changes == 0;
        port.Changes |= changes;
        if (isNew && _isRunning)
            PortEvent(number);
    }

    private void PortEvent(int number)
    {
        if (Fault != XhciFault.NoPortEvents)
            Event((ulong)number << 24, 1u << 24, 34 << 10);
    }

    private void Event(ulong parameter, uint status, uint control)
    {
        if (!_isRunning)
            return;
        var next = (_enqueue + 1) % _segmentEntries;
        if (_segment + next * 16 == _dequeue)
        {
            Mistakes.Add("the event ring is full");
            return;
        }

        var entry = _memory.At(_segment + _enqueue * 16, 16);
        BinaryPrimitives.WriteUInt64LittleEndian(entry, parameter);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], status);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[12..], control & ~1u | _eventCycle);
        _enqueue = next;
        if (next == 0)
            _eventCycle ^= 1;
        _pending |= 1 << 3;
        if ((_management & 2) != 0 && (Get(Operational) & 4) != 0)
            Interrupt.Raise();
    }

    private void RunCommands()
    {
        while (_isRunning)
        {
            var (parameter, _, control) = Take(_command);
            if ((control & 1) != _commandCycle)
                return;
            var type = control >> 10 & 0x3F;
            if (type == 6)
            {
                Follow(parameter, control, ref _command, ref _commandCycle);
                continue;
            }

            var at = _command;
            _command += 16;
            if (PullOutAt is { } pull && pull.Type == type)
            {
                PullOutAt = null;
                Remove(pull.Port);
            }

            var slot = control >> 24;
            var code = type switch
            {
                9 => Enable(control >> 16 & 0x1F, out slot),
                10 => Disable(slot),
                11 => Address(slot, parameter),
                13 => Evaluate(slot, parameter),
                15 => Stop(slot, control >> 16 & 0x1F),
                _ => Wrong($"command {type}"),
            };
            if (Fault == XhciFault.CommandsHang || code == 0)
                return;
            Event(Fault == XhciFault.WrongCommand ? at + 16 : at, code << 24, 33 << 10 | slot << 24);
        }
    }

    private uint Wrong(string what)
    {
        Mistakes.Add(what);
        return 5;
    }

    private uint Enable(uint type, out uint slot)
    {
        slot = 0;
        for (var i = 1u; i <= _enabledSlots && slot == 0; i++)
            slot = _slots[i] is null ? i : 0;
        if (slot == 0)
            return 9;
        _slots[slot] = new Slot { Type = type };
        if (Fault == XhciFault.WrongSlot)
            slot = _enabledSlots + 1;
        return 1;
    }

    private uint Disable(uint slot)
    {
        if (slot > _enabledSlots || _slots[slot] is null)
            return 11;
        Require(!_slots[slot]!.IsBusy, "a slot was disabled with a transfer under way");
        _slots[slot] = null;
        return 1;
    }

    private uint Stop(uint slot, uint endpoint)
    {
        if (slot > _enabledSlots || _slots[slot] is not { } state)
            return 11;
        Require(endpoint == 1, "a wrong endpoint");
        if (!state.IsBusy)
            return 19;
        state.IsBusy = false;
        Event(state.Ring - 32, 26u << 24, 32 << 10 | 1 << 16 | slot << 24);
        return 1;
    }

    private uint Address(uint slot, ulong input)
    {
        if (slot > _enabledSlots || _slots[slot] is not { } state)
            return 11;
        Require((input & 0x3F) == 0, "the input context is not aligned");
        Require(Dword(input) == 0 && Dword(input + 4) == 3, "not the slot and the default endpoint");
        var context = input + (ulong)_contextBytes;
        var port = Dword(context + 4) >> 16 & 0xFF;
        if (port is 0 or > Ports || Dword(context) >> 27 != 1)
            return Wrong("a bad slot context");
        var at = _ports[port - 1];
        Require(state.Type == (at.IsUsb3 ? Usb3SlotType : 0), "the slot is of the wrong type");
        Require(_slots.Count(other => other?.Port == port) == 0, "the port has a slot already");
        state.Port = port;
        var output = Qword(_contexts + slot * 8);
        Require(_memory.At(output, 32 * _contextBytes).IndexOfAnyExcept((byte)0) < 0, "the device's context is not empty");
        if (at.Device is not { } device || !at.IsEnabled || device.FailsAddress)
            return 4;
        if (device.HangsAddress)
            return 0;
        Require((Dword(context) >> 20 & 0xF) == device.Speed, "the wrong speed");
        ReadEndpoint(state, context + (ulong)_contextBytes);
        Require(state.PacketBytes == device.Speed switch { 1 or 2 => 8, 3 => 64, _ => 512 }, "the wrong first packet");
        state.Ring = Qword(context + (ulong)_contextBytes + 8) & ~0xFUL;
        state.Cycle = Dword(context + (ulong)_contextBytes + 8) & 1;
        BinaryPrimitives.WriteUInt32LittleEndian(_memory.At(output + 12, 4), 2u << 27 | slot);
        state.IsAddressed = true;
        return 1;
    }

    private uint Evaluate(uint slot, ulong input)
    {
        if (slot > _enabledSlots || _slots[slot] is not { IsAddressed: true } state)
            return 11;
        Require(Dword(input) == 0 && Dword(input + 4) == 2, "not the default endpoint alone");
        ReadEndpoint(state, input + 2 * (ulong)_contextBytes);
        return 1;
    }

    private void ReadEndpoint(Slot state, ulong context)
    {
        var second = Dword(context + 4);
        Require((second >> 3 & 7) == 4 && (second >> 1 & 3) == 3, "not a control endpoint with three tries");
        Require(Dword(context + 16) == 8, "the wrong average length");
        state.PacketBytes = (int)(second >> 16);
    }

    // One control transfer that reads (§4.11.2.2).
    private void Transfer(int slot, uint target)
    {
        Require(_isRunning && target == 1, "a wrong doorbell");
        if (_slots[slot] is not { IsAddressed: true } state)
        {
            Mistakes.Add("a transfer without an address");
            return;
        }

        var (setup, setupStatus, setupControl) = Next(state, out var setupAt);
        var (data, dataStatus, dataControl) = Next(state, out var dataAt);
        var (_, _, statusControl) = Next(state, out var statusAt);
        Require((setupControl >> 10 & 0x3F) == 2 && setupStatus == 8 && (setupControl & 1 << 6) != 0 && (setupControl >> 16 & 3) == 3, "a bad setup stage");
        Require((dataControl >> 10 & 0x3F) == 3 && (dataControl & 1 << 16) != 0 && (dataControl & 1 << 2) != 0, "a bad data stage");
        Require((statusControl >> 10 & 0x3F) == 4 && (statusControl & 1 << 16) == 0 && (statusControl & 1 << 5) != 0, "a bad status stage");
        var length = (int)(setup >> 48);
        Require((dataStatus & 0x1FFFF) == length, "two lengths");
        Require((uint)setup == 0x0100_0680, "not the device descriptor");
        var port = _ports[state.Port - 1];
        if (port.Device is not { } device || !port.IsEnabled)
        {
            Finish(setupAt, 4, 0);
            return;
        }

        if (device.IsSilent)
        {
            state.IsBusy = true;
            return;
        }

        var answer = device.Descriptor.AsSpan(0, Math.Min(length, device.Descriptor.Length));
        if (device.Stalls)
        {
            Finish(dataAt, 6, (uint)length);
            return;
        }

        if (device.PacketBytes != state.PacketBytes && answer.Length > Math.Min(device.PacketBytes, state.PacketBytes))
        {
            Finish(dataAt, 3, (uint)length);        // babble
            return;
        }

        answer.CopyTo(_memory.At(data, length));
        if (answer.Length < length)
            Finish(dataAt, 13, (uint)(length - answer.Length));
        Finish(statusAt, 1, 0);

        void Finish(ulong at, uint code, uint left) => Event(at, code << 24 | left, 32 << 10 | 1 << 16 | (uint)slot << 24);
    }

    private (ulong Parameter, uint Status, uint Control) Next(Slot state, out ulong at)
    {
        while (true)
        {
            at = state.Ring;
            var entry = Take(at);
            Require((entry.Control & 1) == state.Cycle, "a transfer is not complete");
            if ((entry.Control >> 10 & 0x3F) != 6)
            {
                state.Ring += 16;
                return entry;
            }

            Follow(entry.Parameter, entry.Control, ref state.Ring, ref state.Cycle);
        }
    }

    private static void Follow(ulong parameter, uint control, ref ulong at, ref uint cycle)
    {
        at = parameter & ~0xFUL;
        cycle ^= control >> 1 & 1;
    }

    private (ulong Parameter, uint Status, uint Control) Take(ulong at) => (Qword(at), Dword(at + 8), Dword(at + 12));

    private uint Dword(ulong at) => BinaryPrimitives.ReadUInt32LittleEndian(_memory.At(at, 4));

    private ulong Qword(ulong at) => BinaryPrimitives.ReadUInt64LittleEndian(_memory.At(at, 8));

    private uint Get(int at) => BinaryPrimitives.ReadUInt32LittleEndian(Bytes[at..]);

    private ulong Get64(int at) => BinaryPrimitives.ReadUInt64LittleEndian(Bytes[at..]);

    private void Set(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Bytes[at..], value);

    private void Require(bool condition, string what)
    {
        if (!condition)
            Mistakes.Add(what);
    }

    private sealed class Port(bool isUsb3)
    {
        public bool IsUsb3 { get; } = isUsb3;

        public SimulatedUsbDevice? Device;
        public bool IsPowered = true;
        public bool IsEnabled;
        public bool IsStuck;
        public uint Changes;
    }

    private sealed class Slot
    {
        public uint Type;
        public uint Port;
        public ulong Ring;
        public uint Cycle;
        public int PacketBytes;
        public bool IsAddressed;
        public bool IsBusy;
    }
}
