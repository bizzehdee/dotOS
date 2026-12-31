using System.Buffers.Binary;
using DotOS.Sdk.Testing;

namespace DotOS.Tests.Analyzers.Usb;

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

    /// <summary>Takes no endpoints: the bus is full.</summary>
    NoBandwidth,
}

public enum FirmwareManners
{
    Absent,
    LetsGo,
    LetsGoLate,
    NeverLetsGo,
}

/// <summary>What a port does when it is suspended (#234).</summary>
internal enum SleepManners
{
    Sleeps,
    StaysAwake,
    DoesNotWake,
}

/// <summary>
/// An xHCI controller (#81), written from the xHCI 1.2c specification and not from the driver: registers, extended capabilities, ports, a
/// command ring, an event ring, and devices with their endpoints (<see cref="SimulatedUsbDevice"/>), also behind hubs (#82). It acts at once, on the thread that rings a doorbell; what the driver does wrong goes to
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
    private const uint AddressOffset = 20;          // a device's address is not its slot's number
    private const uint Disabled = 0;
    private const uint Running = 1;
    private const uint Halted = 2;
    private const uint Stopped = 3;
    private const uint ContextStateError = 19;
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
        if (at.IsUsb3)
            device.Reset();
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

    /// <summary>It comes after the driver has read the port and before that acknowledges the change it has seen.</summary>
    public (int Port, SimulatedUsbDevice Device)? PlugInBeforeAcknowledged { get; set; }

    /// <summary>The machine sleeps (#109), and nothing on the bus has power meanwhile.</summary>
    public void LosePower() => Act(() =>
    {
        Require(!_isRunning, "it was running when the machine fell asleep");
        _isRunning = false;
        _management = 0;
        ResetState();
        foreach (var port in _ports)
        {
            port.Device?.LosePower();
            port.IsEnabled = port.IsUsb3 && port.Device is not null;
            port.Link = 0;
            port.Changes = port.Device is null ? 0 : ConnectionChange;
        }

        Render();
    });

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
                NotRunning("CRCR");
                (_command, _commandCycle) = (value & ~0x3FU, value & 1);
                break;
            case Operational + 0x18 + 4:
                NotRunning("CRCR");
                _command = _command & uint.MaxValue | (ulong)value << 32;
                break;
            case Operational + 0x30 + 4:
                NotRunning("DCBAAP");
                _contexts = Get64(at - 4);
                Require((_contexts & 0x3F) == 0, "the context array is not aligned");
                break;
            case Operational + 0x38:
                NotRunning("CONFIG");
                Require(value is > 0 and <= Slots, "more slots than there are");
                _enabledSlots = value;
                break;
            case Interrupter:
                _management = value & 2;
                break;
            case Interrupter + 0x10 + 4:
                NotRunning("ERSTBA");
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

    private void NotRunning(string register) => Require(!_isRunning, register + " was written while it runs");

    private void Reset()
    {
        Require(!_isRunning, "it was reset while it runs");
        ResetState();
        foreach (var port in _ports)
        {
            port.IsEnabled = port.IsUsb3 && port.Device is not null;
            port.Device?.Reset();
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
            var link = port.IsStuck ? 6u : port.Device is null ? 5u : port.IsEnabled ? port.Link : 7u;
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
        if ((value & AllChanges) != 0 && PlugInBeforeAcknowledged is { } late && late.Port == number)
        {
            PlugInBeforeAcknowledged = null;
            (port.Device, port.IsEnabled) = (late.Device, port.IsUsb3);
            if (port.IsUsb3)
                late.Device.Reset();
            Change(number, ConnectionChange);
        }

        port.Changes &= ~(value & AllChanges);
        port.IsPowered = (value & 1 << 9) != 0;
        Require(port.IsPowered, "a port lost its power");
        if ((value & 1 << 16) != 0)
            WriteLink(number, port, value >> 5 & 0xF);
        if ((value & 2) != 0)
        {
            Require(!port.IsUsb3 && !_slots.Any(slot => slot?.Device is not null && slot.Device == port.Device), "a port was turned off");
            port.IsEnabled = false;
        }

        var isWarm = port.IsUsb3 && (value & 1u << 31) != 0;
        if (((value & 1 << 4) == 0 && !isWarm) || port.Device is null)
            return;
        var isDone = !port.Device.FailsReset;
        port.IsStuck &= !isWarm || !isDone;
        port.IsEnabled = isDone && !port.IsStuck;
        port.Link = 0;
        port.Device.Reset();
        Change(number, ResetChange | (isWarm ? WarmResetChange : 0));
    }

    private void Remove(int number)
    {
        var port = _ports[number - 1];
        port.Device = null;
        port.IsEnabled = port.IsStuck = false;
        port.Link = 0;
        Change(number, ConnectionChange);
    }

    /// <summary>What it does with a port that is to sleep or to wake.</summary>
    public SleepManners SleepManners { get; set; }

    /// <summary>How often a port went to sleep.</summary>
    public int Sleeps { get; private set; }

    /// <summary>Called when a port goes to sleep, before the driver knows it.</summary>
    public Action? FallingAsleep { get; set; }

    public bool IsAsleep(int port) => _ports[port - 1].Link == 3;

    // Port suspend and resume (§4.15.1, §4.15.2.2).
    private void WriteLink(int number, Port port, uint link)
    {
        switch (link)
        {
            case 3:
                Require(port.IsEnabled && port.Link == 0, "a port was suspended that is not on");
                Require(!_slots.Any(slot => slot?.Device is not null && slot.Device == port.Device && slot.Endpoints.Any(each => each.State == Running)), "a port was suspended while an endpoint runs");
                if (SleepManners == SleepManners.StaysAwake)
                    return;
                port.Link = 3;
                Sleeps++;
                FallingAsleep?.Invoke();
                return;
            case 15:
                Require(!port.IsUsb3 && port.Link == 3, "a port was resumed that does not sleep");
                (port.Link, port.ResumedAt) = (15, Environment.TickCount64);
                return;
            case 0:
                Require(port.IsUsb3 ? port.Link == 3 : port.Link == 15 && Environment.TickCount64 - port.ResumedAt >= 19, "a port was not resumed as it has to be");
                if (SleepManners == SleepManners.DoesNotWake)
                    return;
                port.Link = 0;
                Change(number, 1 << 22);
                return;
            default:
                Mistakes.Add($"a link was set to {link}");
                return;
        }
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
                12 => Configure(slot, parameter),
                13 => Evaluate(slot, parameter),
                14 => ResetEndpoint(slot, control >> 16 & 0x1F),
                15 => Stop(slot, control >> 16 & 0x1F),
                16 => SetDequeue(slot, control >> 16 & 0x1F, parameter),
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
        Require(!Enumerable.Range(1, 31).Any(each => IsBusy(_slots[slot]!.Endpoints[each])), "a slot was disabled with a transfer under way");
        Require(!_slots.Any(other => other?.Hub == slot), "a hub was given up before what is behind it");
        _slots[slot] = null;
        return 1;
    }

    private uint Stop(uint slot, uint endpoint)
    {
        if (Find(slot, endpoint) is not { } state)
            return 11;
        if (state.State != Running)
            return ContextStateError;
        var isBusy = IsBusy(state);
        state.State = Stopped;
        Finish(slot, endpoint, state.Ring, isBusy ? 26u : 27u, 0);
        return 1;
    }

    private uint ResetEndpoint(uint slot, uint endpoint)
    {
        if (Find(slot, endpoint) is not { } state)
            return 11;
        if (state.State != Halted)
            return ContextStateError;
        state.State = Stopped;
        state.Sequence = 0;
        return 1;
    }

    private uint SetDequeue(uint slot, uint endpoint, ulong pointer)
    {
        if (Find(slot, endpoint) is not { } state)
            return 11;
        if (state.State != Stopped)
            return ContextStateError;
        (state.Ring, state.Cycle) = (pointer & ~0xFUL, (uint)pointer & 1);
        return 1;
    }

    private Endpoint? Find(uint slot, uint endpoint) => slot <= _enabledSlots && _slots[slot] is { IsAddressed: true } state && state.Endpoints[endpoint].State != Disabled ? state.Endpoints[endpoint] : null;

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
        state.Port = port;
        state.Route = Dword(context) & 0xF_FFFF;
        var output = Qword(_contexts + slot * 8);
        Require(_memory.At(output, 32 * _contextBytes).IndexOfAnyExcept((byte)0) < 0, "the device's context is not empty");
        var device = Locate(state);
        // A USB 3 packet finds its way by the route, all others by the address alone.
        Require(Reachable().Count(each => each.IsWaitingForAddress && each.Speed != SimulatedUsbDevice.Super) <= 1, "two devices are without an address");
        if (device is null || device.FailsAddress)
            return 4;
        if (device.HangsAddress)
            return 0;
        Require(_slots.Count(other => other?.Device == device) == 0, "the device has a slot already");
        Require((Dword(context) >> 20 & 0xF) == device.Speed, "the wrong speed");
        CheckHubs(state, context, device);
        var endpoint = state.Endpoints[1];
        ReadDefaultEndpoint(endpoint, context + (ulong)_contextBytes);
        Require(endpoint.PacketBytes == device.Speed switch { 1 or 2 => 8, 3 => 64, _ => 512 }, "the wrong first packet");
        endpoint.Ring = Qword(context + (ulong)_contextBytes + 8) & ~0xFUL;
        endpoint.Cycle = Dword(context + (ulong)_contextBytes + 8) & 1;
        endpoint.State = Running;
        BinaryPrimitives.WriteUInt32LittleEndian(_memory.At(output + 12, 4), 2u << 27 | slot + AddressOffset);
        state.IsAddressed = true;
        state.Device = device;
        device.IsWaitingForAddress = false;
        return 1;
    }

    // Which hub it hangs on, and which one translates for it (§6.2.2, §8.9).
    private void CheckHubs(Slot state, ulong context, SimulatedUsbDevice device)
    {
        var hub = _ports[state.Port - 1].Device!;
        var (translator, translatorPort) = (0u, 0u);
        for (var route = state.Route; route != 0; route >>= 4)
        {
            var slot = (uint)Array.FindIndex(_slots, other => other?.Device == hub);
            var port = (uint)hub.Children.First(child => Math.Min(child.Key, 15) == (route & 0xF)).Key;
            Require(_slots[slot] is { IsHub: true } known && known.HubPorts >= port, "the controller does not know that it is a hub");
            state.Hub = slot;
            if (hub.Speed == SimulatedUsbDevice.High)
                (translator, translatorPort) = (slot, port);
            hub = hub.Children[(int)port];
        }

        if (device.Speed is not (SimulatedUsbDevice.Low or SimulatedUsbDevice.Full))
            (translator, translatorPort) = (0, 0);
        Require((Dword(context + 8) & 0xFFFF) == (translator | translatorPort << 8), "the wrong translator");
    }

    // The device that a slot is for, if it is still there.
    private SimulatedUsbDevice? Locate(Slot state)
    {
        var port = _ports[state.Port - 1];
        var at = port.IsEnabled ? port.Device : null;
        for (var route = state.Route; route != 0 && at is not null; route >>= 4)
            at = at.Children.FirstOrDefault(child => Math.Min(child.Key, 15) == (route & 0xF)).Value;
        return at;
    }

    private IEnumerable<SimulatedUsbDevice> Reachable()
    {
        return _ports.Where(port => port.IsEnabled && port.Device is not null).SelectMany(port => All(port.Device!));

        static IEnumerable<SimulatedUsbDevice> All(SimulatedUsbDevice device) => [device, .. device.Children.Values.SelectMany(All)];
    }

    private uint Evaluate(uint slot, ulong input)
    {
        if (Find(slot, 1) is not { } state)
            return 11;
        Require(Dword(input) == 0 && Dword(input + 4) == 2, "not the default endpoint alone");
        ReadDefaultEndpoint(state, input + 2 * (ulong)_contextBytes);
        return 1;
    }

    private void ReadDefaultEndpoint(Endpoint state, ulong context)
    {
        var second = Dword(context + 4);
        Require((second >> 3 & 7) == 4 && (second >> 1 & 3) == 3, "not a control endpoint with three tries");
        Require(Dword(context + 16) == 8, "the wrong average length");
        state.PacketBytes = (int)(second >> 16);
    }

    private uint Configure(uint slot, ulong input)
    {
        if (Find(slot, 1) is null)
            return 11;
        var state = _slots[slot]!;
        var (drop, add) = (Dword(input), Dword(input + 4));
        Require((drop & 3) == 0 && (add & 3) == 1, "not the slot, or the default endpoint");
        var context = input + (ulong)_contextBytes;
        Require((Dword(context) & 0xF_FFFF) == state.Route && (Dword(context + 4) >> 16 & 0xFF) == state.Port, "the device moved");
        if (Fault == XhciFault.NoBandwidth)
            return 8;
        for (var i = 2; i < 32; i++)
        {
            var endpoint = state.Endpoints[i];
            if ((drop & 1u << i) != 0)
            {
                Require(!IsBusy(endpoint), "an endpoint was dropped with a transfer under way");
                endpoint.State = Disabled;
            }

            if ((add & 1u << i) == 0)
                continue;
            Require(endpoint.State == Disabled, "an endpoint was added twice");
            var at = context + (ulong)(i * _contextBytes);
            var second = Dword(at + 4);
            endpoint.Type = second >> 3 & 7;
            endpoint.PacketBytes = (int)(second >> 16);
            var isInterrupt = endpoint.Type is 3 or 7;
            Require(endpoint.Type is 2 or 3 or 6 or 7 && endpoint.Type >= 6 == (i % 2 == 1), "a wrong type of endpoint");
            Require((second >> 1 & 3) == 3, "not three tries");
            Require(endpoint.PacketBytes == state.Device!.PacketOf(EndpointAddress(i)), "the wrong packet size");
            var most = Dword(at) >> 24 << 16 | Dword(at + 16) >> 16;
            Require(most == (isInterrupt ? endpoint.PacketBytes * ((second >> 8 & 0xFF) + 1) : 0), "the wrong payload of an interval");
            Require((Dword(at + 16) & 0xFFFF) != 0 && (Dword(at) & 0xFFFF) == 0, "a bad endpoint context");
            Require(!isInterrupt || (Dword(at) >> 16 & 0xFF) <= 15, "a bad interval");
            (endpoint.Ring, endpoint.Cycle) = (Qword(at + 8) & ~0xFUL, Dword(at + 8) & 1);
            endpoint.Sequence = 0;
            endpoint.State = Running;
        }

        Require(Dword(context) >> 27 == Enumerable.Range(1, 31).Last(i => state.Endpoints[i].State != Disabled), "the wrong last endpoint");
        state.IsHub = (Dword(context) & 1 << 26) != 0;
        state.HubPorts = Dword(context + 4) >> 24;
        state.ThinkTime = Dword(context + 8) >> 16 & 3;
        Require(state.IsHub == (state.HubPorts != 0) && (!state.IsHub || state.Device!.IsHub), "a hub that is none");
        return 1;
    }

    private static byte EndpointAddress(int index) => (byte)(index / 2 | (index % 2 == 1 ? 0x80 : 0));

    private void Transfer(int slot, uint target)
    {
        Require(_isRunning && target is > 0 and < 32, "a wrong doorbell");
        if (Find((uint)slot, target) is not { } state)
        {
            Mistakes.Add("a transfer without an address, or to no endpoint");
            return;
        }

        Require(_ports[_slots[slot]!.Port - 1].Link == 0, "a transfer to a port that sleeps");

        // One that has halted takes no notice (§4.6.8): the driver may not have heard of it yet.
        if (state.State == Stopped)
            state.State = Running;
        Pump((uint)slot, target);
    }

    /// <summary>A device has something to say that it had not before.</summary>
    public void Stir() => Act(() =>
    {
        for (var slot = 1u; slot <= _enabledSlots; slot++)
        {
            for (var endpoint = 1u; endpoint < 32; endpoint++)
            {
                if (_slots[slot]?.Endpoints[endpoint] is { State: Running })
                    Pump(slot, endpoint);
            }
        }

        Render();
    });

    /// <summary>The slot of a device, as its driver described it.</summary>
    public (bool IsHub, uint Ports, uint ThinkTime) HubOf(SimulatedUsbDevice device) =>
        _slots.FirstOrDefault(slot => slot?.Device == device) is { } slot ? (slot.IsHub, slot.HubPorts, slot.ThinkTime) : default;

    // As far as the device goes along.
    private void Pump(uint slot, uint index)
    {
        var state = _slots[slot]!;
        var endpoint = state.Endpoints[index];
        while (endpoint.State == Running && IsBusy(endpoint))
        {
            var (ring, cycle) = (endpoint.Ring, endpoint.Cycle);
            var device = Locate(state) == state.Device ? state.Device : null;
            if (index == 1 ? Control(slot, endpoint, device) : Data(slot, index, endpoint, device))
                continue;
            // Nothing happened: it is asked again later.
            if (endpoint.State == Running)
                (endpoint.Ring, endpoint.Cycle) = (ring, cycle);
            return;
        }
    }

    // One bulk or interrupt transfer (§4.11.2.1); false when the device has no answer yet.
    private bool Data(uint slot, uint index, Endpoint endpoint, SimulatedUsbDevice? device)
    {
        var entries = Together(endpoint, 1);
        var total = entries.Sum(entry => entry.Length);
        var address = EndpointAddress((int)index);
        if (device is null)
            return Break(slot, index, endpoint, entries[0], 4);
        var other = device.Endpoints[address];
        if (other.IsHalted)
            return Break(slot, index, endpoint, entries[0], 6);
        if (other.FailsOnce)
        {
            other.FailsOnce = false;
            return Break(slot, index, endpoint, entries[0], 4);
        }

        if (address < 0x80)
        {
            if (other.IsSilent)
                return false;
            var data = new byte[total];
            var at = 0;
            foreach (var entry in entries)
            {
                _memory.At(entry.Data, entry.Length).CopyTo(data.AsSpan(at));
                at += entry.Length;
            }

            if (other.Sink?.Invoke(data) == false)
                return other.IsHalted && Break(slot, index, endpoint, entries[0], 6);
            Count(endpoint, other);
            if (other.Sink is null)
                other.Received.Add(data);
            Finish(slot, index, entries[^1].At, 1, 0);
            return true;
        }

        if (other.Next() is not { } answer)
            return other.IsHalted && Break(slot, index, endpoint, entries[0], 6);
        if (answer.Length > total)
            return Break(slot, index, endpoint, entries[0], 3);
        Count(endpoint, other);
        Fill(slot, index, entries, answer, endsHere: true);
        return true;
    }

    private void Count(Endpoint endpoint, SimulatedEndpoint other) => Require(endpoint.Sequence++ == other.Sequence++, "the two sides count differently");

    // The device's answer goes where the entries say, and a short one is announced where it ends.
    private void Fill(uint slot, uint index, List<Entry> entries, byte[] answer, bool endsHere)
    {
        var at = 0;
        foreach (var entry in entries)
        {
            var count = Math.Min(entry.Length, answer.Length - at);
            answer.AsSpan(at, count).CopyTo(_memory.At(entry.Data, entry.Length));
            at += count;
            if (count == entry.Length)
                continue;
            Require((entry.Control & 1 << 2) != 0, "nobody hears of a short answer");
            Finish(slot, index, entry.At, 13, (uint)(entry.Length - count));
            // The last one may be announced as well (§4.10.1.1).
            if (endsHere && entry.At != entries[^1].At)
                Finish(slot, index, entries[^1].At, 13, (uint)entries[^1].Length);
            return;
        }

        if (endsHere)
            Finish(slot, index, entries[^1].At, 1, 0);
    }

    // One control transfer (§4.11.2.2).
    private bool Control(uint slot, Endpoint state, SimulatedUsbDevice? device)
    {
        var first = Together(state, 2)[0];
        Require(first.Length == 8 && (first.Control & 1 << 6) != 0, "a bad setup stage");
        var setup = first.Data;
        var length = (int)(setup >> 48);
        var isIn = (setup & 0x80) != 0;
        Require((first.Control >> 16 & 3) == (length == 0 ? 0u : isIn ? 3u : 2u), "a wrong kind of transfer");
        var data = length == 0 ? [] : Together(state, 3);
        Require(data.Sum(entry => entry.Length) == length, "two lengths");
        Require(data.Count == 0 || (data[0].Control & 1 << 16) != 0 == isIn, "the data goes the wrong way");
        var last = Together(state, 4)[0];
        Require((last.Control & 1 << 16) != 0 == (length == 0 || !isIn) && (last.Control & 1 << 5) != 0, "a bad status stage");
        if (device is null)
            return Break(slot, 1, state, first, 4);
        if (device.IsSilent)
            return false;
        var sent = new byte[isIn ? 0 : length];
        var at = 0;
        foreach (var entry in isIn ? [] : data)
        {
            _memory.At(entry.Data, entry.Length).CopyTo(sent.AsSpan(at));
            at += entry.Length;
        }

        var answer = device.Stalls ? null : device.Answer(setup, sent);
        if (answer is null)
            return Break(slot, 1, state, data.Count == 0 ? last : data[0], 6);
        answer = answer.AsSpan(0, Math.Min(isIn ? length : 0, answer.Length)).ToArray();
        if (device.PacketBytes != state.PacketBytes && answer.Length > Math.Min(device.PacketBytes, state.PacketBytes))
            return Break(slot, 1, state, data[0], 3);
        if (isIn && data.Count != 0)
            Fill(slot, 1, data, answer, endsHere: false);
        Finish(slot, 1, last.At, 1, 0);
        return true;
    }

    private bool Break(uint slot, uint index, Endpoint endpoint, Entry at, uint code)
    {
        endpoint.State = Halted;
        Finish(slot, index, at.At, code, (uint)at.Length);
        return false;
    }

    private void Finish(uint slot, uint endpoint, ulong at, uint code, uint left) => Event(at, code << 24 | left, 32 << 10 | endpoint << 16 | slot << 24);

    // The next descriptor: entries that are chained, the first of the given type (§3.2.8).
    private List<Entry> Together(Endpoint state, uint type)
    {
        var entries = new List<Entry>();
        while (true)
        {
            var at = state.Ring;
            var (data, status, control) = Take(at);
            Require((control & 1) == state.Cycle, "a transfer is not complete");
            if ((control >> 10 & 0x3F) == 6)
            {
                Require(entries.Count == 0, "a transfer goes around the end");
                Follow(data, control, ref state.Ring, ref state.Cycle);
                continue;
            }

            Require((control >> 10 & 0x3F) == (entries.Count == 0 ? type : 1), "an entry of a wrong type");
            entries.Add(new Entry(at, data, (int)(status & 0x1_FFFF), status >> 17 & 0x1F, control));
            state.Ring += 16;
            if ((control & 1 << 4) == 0 || entries.Count > 64)
                break;
        }

        // §4.10.2.4.
        var total = entries.Sum(entry => entry.Length);
        var done = 0;
        foreach (var entry in type is 1 or 3 ? entries : [])
        {
            done += entry.Length;
            var isLast = entry.At == entries[^1].At;
            Require(entry.Following == (isLast ? 0 : Math.Min(31, (total + state.PacketBytes - 1) / state.PacketBytes - done / state.PacketBytes)), "the wrong number of packets to come");
            Require((entry.Data & 0xFFFF) + (ulong)entry.Length <= 0x1_0000, "an entry goes across 64 KiB");
            Require(type != 1 || (entry.Control & 1 << 5) != 0 == isLast, "its end is not announced once");
        }

        return entries;
    }

    // There is an entry in its ring that it has not dealt with.
    private bool IsBusy(Endpoint state)
    {
        if (state.State != Running)
            return false;
        var (at, cycle) = (state.Ring, state.Cycle);
        for (var i = 0; i < 3; i++)
        {
            var (parameter, _, control) = Take(at);
            if ((control & 1) != cycle)
                return false;
            if ((control >> 10 & 0x3F) != 6)
                return true;
            Follow(parameter, control, ref at, ref cycle);
        }

        return false;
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
        public uint Link;
        public long ResumedAt;
        public uint Changes;
    }

    private sealed class Slot
    {
        public uint Type;
        public uint Port;
        public uint Route;
        public uint Hub;
        public bool IsAddressed;
        public bool IsHub;
        public uint HubPorts;
        public uint ThinkTime;
        public SimulatedUsbDevice? Device;
        public readonly Endpoint[] Endpoints = [.. Enumerable.Range(0, 32).Select(_ => new Endpoint())];
    }

    private sealed class Endpoint
    {
        public uint State;
        public uint Type;
        public ulong Ring;
        public uint Cycle;
        public int PacketBytes;
        public int Sequence;
    }

    private readonly record struct Entry(ulong At, ulong Data, int Length, uint Following, uint Control);
}
