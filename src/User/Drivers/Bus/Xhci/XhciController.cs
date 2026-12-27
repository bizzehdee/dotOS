#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using DotKernel.Abi;
using DotKernel.Drivers.Block;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Usb.Xhci
{
    /// <summary>
    /// An xHCI host controller (#81; xHCI 1.2c) and its own ports. One thread does everything (<see cref="Run"/>), one command or transfer at a
    /// time. A command that never ends, or an event that makes no sense, has the controller reset and set up again: only then is the memory
    /// that it was given the driver's again.
    /// </summary>
    internal sealed class XhciController
    {
        // Capability registers (§5.3).
        private const ulong LengthAt = 0x00;
        private const ulong Structure1At = 0x04;
        private const ulong Structure2At = 0x08;
        private const ulong Capabilities1At = 0x10;
        private const ulong DoorbellOffsetAt = 0x14;
        private const ulong RuntimeOffsetAt = 0x18;
        private const ulong LeastCapabilityBytes = 0x20;

        // Operational registers, after those (§5.4).
        private const ulong CommandAt = 0x00;
        private const ulong StatusAt = 0x04;
        private const ulong PageSizeAt = 0x08;
        private const ulong CommandRingAt = 0x18;
        private const ulong ContextArrayAt = 0x30;
        private const ulong ConfigureAt = 0x38;
        private const ulong PortsAt = 0x400;
        private const ulong PortStride = 0x10;

        private const uint RunBit = 1;
        private const uint ResetController = 1 << 1;
        private const uint InterruptsOn = 1 << 2;

        private const uint Halted = 1;
        private const uint HostError = 1 << 2;
        private const uint EventInterrupt = 1 << 3;
        private const uint NotReady = 1 << 11;
        private const uint ControllerError = 1 << 12;
        private const uint Gone = uint.MaxValue;

        // The first interrupter, in the runtime registers (§5.5.2).
        private const ulong InterrupterAt = 0x20;
        private const ulong ManagementAt = InterrupterAt;
        private const ulong ModerationAt = InterrupterAt + 0x04;
        private const ulong TableSizeAt = InterrupterAt + 0x08;
        private const ulong TableAddressAt = InterrupterAt + 0x10;
        private const ulong DequeueAt = InterrupterAt + 0x18;
        private const ulong RuntimeBytes = 0x40;
        private const uint InterruptPending = 1;
        private const uint InterruptEnabled = 1 << 1;
        private const uint ModerationInterval = 160;            // 40 µs, in units of 250 ns
        private const ulong HandlerBusy = 1 << 3;

        // A port (§5.4.8).
        private const uint Connected = 1;
        private const uint Enabled = 1 << 1;
        private const uint PortReset = 1 << 4;
        private const int LinkShift = 5;
        private const uint LinkInactive = 6;
        private const uint LinkCompliance = 10;
        private const uint Power = 1 << 9;
        private const int SpeedShift = 10;
        private const uint ConnectionChange = 1 << 17;
        private const uint WarmResetChange = 1 << 19;
        private const uint ResetChange = 1 << 21;
        private const uint AllChanges = 0x7F << 17;
        private const uint WarmReset = 1u << 31;
        private const uint Kept = Power | 3 << 14 | 7 << 25;    // writing what was read of the others would change something

        // Extended capabilities (§7).
        private const uint LegacySupport = 1;
        private const uint SupportedProtocol = 2;
        private const uint SmiEnables = 1 | 1 << 4 | 7 << 13;
        private const uint SmiEvents = 7u << 29;

        private const int PageBytes = 4096;
        private const int MaxSlots = 32;                        // each takes two pages of the 256 that the driver may have
        private const int ContextArrayBytes = 256 * 8;
        private const uint DefaultEndpoint = 1;
        private const byte GetDescriptor = 6;
        private const byte FromDevice = 0x80;
        private const uint DeviceDescriptor = 1;
        private const int DeviceDescriptorBytes = 18;

        private const int FirmwareMilliseconds = 1_000;
        private const int HaltMilliseconds = 100;
        private const int ResetMilliseconds = 5_000;
        private const int AnswerMilliseconds = 5_000;
        private const int PortMilliseconds = 1_000;
        private const int SteadyMilliseconds = 100;             // how long a new connection has to last (USB 2.0 §7.1.7.3)
        private const int RecoveryMilliseconds = 10;            // after a reset (USB 2.0 §7.1.7.5) and an address (§9.2.6.3: 2)
        private const int PowerMilliseconds = 20;
        private const int LookMilliseconds = 1_000;
        private const int MaxFailures = 3;

        private readonly RegisterBlock _registers;
        private readonly CompletionWait _wait;
        private readonly Action<string> _log;
        private readonly Action _wasReset;
        private readonly Func<int, DmaBuffer?> _allocate;
        private readonly ulong _operational;
        private readonly ulong _runtime;
        private readonly ulong _doorbells;
        private readonly int _contextBytes;
        private readonly List<RootPort> _ports;
        private readonly UsbDevice?[] _devices;                 // by slot; its memory, also while nothing has the slot
        private readonly DmaBuffer _contexts;
        private readonly DmaBuffer _scratchpads;
        private readonly bool _hasScratchpads;
        private readonly DmaBuffer _input;
        private readonly DmaBuffer _data;
        private readonly ProducerRing _commands;
        private readonly EventRing _events;
        private int _resets;
        private bool _isBroken;

        private ulong _awaited;                                 // the command's address, or 0
        private uint _awaitedSlot;                              // the transfer's device, or 0
        private ulong _awaitedData;
        private Trb _answer;
        private uint _left;

        private XhciController(RegisterBlock registers, Func<int, DmaBuffer?> allocate, CompletionWait wait, Action<string> log, Action wasReset, Layout layout, DmaBuffer[] memory)
        {
            _registers = registers;
            _allocate = allocate;
            _wait = wait;
            _log = log;
            _wasReset = wasReset;
            _operational = layout.Operational;
            _runtime = layout.Runtime;
            _doorbells = layout.Doorbells;
            _contextBytes = layout.ContextBytes;
            _ports = layout.Ports;
            _hasScratchpads = layout.Scratchpads != 0;
            _devices = new UsbDevice?[layout.Slots + 1];
            _contexts = memory[0];
            _commands = new ProducerRing(memory[1]);
            _events = new EventRing(memory[2], memory[3]);
            _input = memory[4];
            _data = memory[5];
            _scratchpads = memory[6];
        }

        /// <summary>Checks what the controller can do, without waiting for it. <see cref="Status.NotImplemented"/> when it does not take 4 KiB pages.</summary>
        /// <param name="allocate">Memory of so many bytes from the start of a page, below 4 GiB when asked for; null when there is none.</param>
        /// <param name="wasReset">Called each time that it has given up all memory it had: only then may it use any.</param>
        public static Status Open(RegisterBlock registers, Func<int, bool, DmaBuffer?> allocate, CompletionWait wait, Action<string> log, Action wasReset, out XhciController? controller)
        {
            controller = null;
            var status = Layout.Read(registers, out var layout);
            if (status != Status.Ok)
                return status;
            DmaBuffer? Allocate(int bytes) => allocate(bytes, !layout!.Has64BitAddresses);
            var sizes = new[]
            {
                ContextArrayBytes, ProducerRing.Bytes, EventRing.Bytes, EventRing.TableBytes, UsbDevice.ContextBytes + 64, PageBytes, layout!.Scratchpads == 0 ? 8 : layout.Scratchpads * 8,
            };
            var memory = new DmaBuffer[sizes.Length];
            for (var i = 0; i < sizes.Length; i++)
            {
                var allocated = Allocate(sizes[i]);
                if (allocated == null)
                    return Status.QuotaExceeded;
                memory[i] = allocated;
            }

            for (var i = 0; i < layout.Scratchpads; i++)
            {
                var page = Allocate(PageBytes);
                if (page == null)
                    return Status.QuotaExceeded;
                memory[6].Write64(i * 8, page.PhysicalAddress);
            }

            memory[6].SyncForDevice();
            controller = new XhciController(registers, Allocate, wait, log, wasReset, layout, memory);
            return Status.Ok;
        }

        public void Cancel() => _wait.Cancel();

        /// <summary>After <see cref="Run"/> has returned: it takes its hands off all memory.</summary>
        public void Stop(bool surprise)
        {
            if (surprise)
                return;
            WriteOperational(CommandAt, 0);
            CompletionWait.PollStopping(() => (ReadOperational(StatusAt) & Halted) != 0, HaltMilliseconds);
        }

        /// <summary>Until it is cancelled, or the controller does not work any more.</summary>
        public void Run()
        {
            TakeFromFirmware();
            while (!_wait.IsCancelled)
            {
                var isUp = SetUp();
                if (isUp)
                    _log(_ports.Count + (_ports.Count == 1 ? " port" : " ports"));
                if (isUp && Work() || _wait.IsCancelled)
                    return;
                if (_resets++ == MaxFailures)
                {
                    _log("the controller does not work and is not used any more");
                    Stop(surprise: false);
                    return;
                }

                _log("the controller " + (isUp ? "failed" : "did not start") + "; resetting it");
            }
        }

        // The firmware may use it for its own keyboard until it is asked not to (§4.22.1).
        private void TakeFromFirmware()
        {
            foreach (var at in Layout.Extended(_registers))
            {
                if ((_registers.Read32(at) & 0xFF) != LegacySupport)
                    continue;
                _registers.Write8(at + 3, 1);
                if (!_wait.Poll(() => (_registers.Read8(at + 2) & 1) == 0, FirmwareMilliseconds) && !_wait.IsCancelled)
                {
                    _log("the firmware does not let go of the controller; taking it");
                    _registers.Write8(at + 2, 0);
                }

                _registers.Write32(at + 4, _registers.Read32(at + 4) & ~SmiEnables | SmiEvents);
            }
        }

        private bool SetUp()
        {
            WriteOperational(CommandAt, ReadOperational(CommandAt) & ~(RunBit | InterruptsOn));
            _wait.Poll(() => (ReadOperational(StatusAt) & Halted) != 0, HaltMilliseconds);
            if (ReadOperational(StatusAt) == Gone)
                return false;
            WriteOperational(CommandAt, ResetController);
            Thread.Sleep(1);
            if (!_wait.Poll(() => (ReadOperational(CommandAt) & ResetController) == 0 && (ReadOperational(StatusAt) & NotReady) == 0, ResetMilliseconds))
                return false;

            _isBroken = false;
            _contexts.Span.Clear();
            if (_hasScratchpads)
                _contexts.Write64(0, _scratchpads.PhysicalAddress);
            _contexts.SyncForDevice();
            _commands.Reset();
            _events.Reset();
            foreach (var port in _ports)
            {
                port.Slot = 0;
                port.IsChanged = true;
                port.IsAsBefore = port.Failures != 0;
            }

            _wasReset();
            WriteOperational(ConfigureAt, (uint)_devices.Length - 1);
            WriteAddress(_operational + ContextArrayAt, _contexts.PhysicalAddress);
            WriteAddress(_operational + CommandRingAt, _commands.Address | Trb.CycleBit);
            _registers.Write32(_runtime + TableSizeAt, 1);
            WriteAddress(_runtime + DequeueAt, _events.Next);
            WriteAddress(_runtime + TableAddressAt, _events.TableAddress);
            _registers.Write32(_runtime + ModerationAt, ModerationInterval);
            _registers.Write32(_runtime + ManagementAt, InterruptEnabled | InterruptPending);
            WriteOperational(CommandAt, RunBit | InterruptsOn);
            if (!_wait.Poll(() => (ReadOperational(StatusAt) & Halted) == 0, HaltMilliseconds))
                return false;

            var isOff = false;
            foreach (var port in _ports)
            {
                var value = ReadPort(port);
                if ((value & Power) != 0)
                    continue;
                WritePort(port, value, Power);
                isOff = true;
            }

            if (isOff)
                Thread.Sleep(PowerMilliseconds);
            return true;
        }

        // True when it was cancelled; false when the controller has to be reset.
        private bool Work()
        {
            while (true)
            {
                Drain();
                if (_wait.IsCancelled)
                    return true;
                if (_isBroken)
                    return false;
                var port = _ports.Find(each => each.IsChanged);
                if (port != null)
                {
                    Look(port);
                    continue;
                }

                _resets = 0;
                if (!_wait.Idle(LookMilliseconds))
                    return true;
                // One whose event was lost.
                foreach (var each in _ports)
                    each.IsChanged |= (ReadPort(each) & AllChanges) != 0;
            }
        }

        private void Look(RootPort port)
        {
            port.IsChanged = false;
            var value = ReadPort(port);
            if (value == Gone)
            {
                _isBroken = true;
                return;
            }

            WritePort(port, value, value & AllChanges);
            var isConnected = (value & Connected) != 0;
            if (port.Slot != 0 && (!isConnected || (value & (ConnectionChange | Enabled)) != Enabled))
            {
                _log("port " + port.Number + ": the device is gone");
                Release(port);
            }

            if ((value & ConnectionChange) != 0)
            {
                // After a reset every device looks newly plugged in: one that brings the controller down must not get to do so for ever.
                port.Failures = port.IsAsBefore ? port.Failures : 0;
                port.IsAsBefore = false;
            }

            // A link that did not come up is not connected, and only a warm reset helps it (§4.19.1.2).
            var isStuck = port.IsUsb3 && (value >> LinkShift & 0xF) is LinkInactive or LinkCompliance;
            if (_isBroken || port.Slot != 0 || (!isConnected && !isStuck) || port.Failures == MaxFailures)
                return;

            var status = BringUp(port, isStuck);
            if (status == Status.Ok || status == Status.DeviceRemoved)
                return;
            port.Failures++;
            port.IsChanged = port.Failures < MaxFailures;
            _log("port " + port.Number + ": the device does not work: " + ((ulong)status).ToString() + (port.IsChanged ? "; trying again" : "; leaving it alone"));
        }

        // DeviceRemoved when something else happens at the port, which is looked at then.
        private Status BringUp(RootPort port, bool isStuck)
        {
            var isMoving = _wait.Poll(() =>
            {
                Drain();
                return port.IsChanged || _isBroken;
            }, SteadyMilliseconds);
            if (isMoving || _wait.IsCancelled)
                return Status.DeviceRemoved;
            var value = ReadPort(port);
            // A USB 3 link comes up by itself (§4.3).
            if (!port.IsUsb3 || isStuck || (value & Enabled) == 0)
            {
                WritePort(port, value, port.IsUsb3 ? WarmReset : PortReset);
                var isDone = _wait.Poll(() =>
                {
                    Drain();
                    return _isBroken || (ReadPort(port) & (ResetChange | WarmResetChange)) != 0 && (ReadPort(port) & PortReset) == 0;
                }, PortMilliseconds);
                value = ReadPort(port);
                if (_isBroken || (value & Connected) == 0)
                    return isStuck && !_isBroken ? Status.DeviceError : Status.DeviceRemoved;
                WritePort(port, value, ResetChange | WarmResetChange);
                if (!isDone || (value & Enabled) == 0)
                    return isDone ? Status.DeviceError : Status.TimedOut;
                Thread.Sleep(RecoveryMilliseconds);
            }

            var speed = (UsbSpeed)(value >> SpeedShift & 0xF);
            var status = Address(port, speed);
            if (status == Status.Ok)
                status = Describe(port, speed);
            if (status == Status.Ok)
                return status;
            Release(port);
            // It may only have been pulled out.
            return (ReadPort(port) & (Connected | ConnectionChange)) == Connected ? status : Status.DeviceRemoved;
        }

        // A slot and an address for the device on the port (§4.3.2 to §4.3.4).
        private Status Address(RootPort port, UsbSpeed speed)
        {
            var status = Command(0, Trb.ControlOf(TrbType.EnableSlot) | port.SlotType << 16);
            if (status != Status.Ok)
                return status;
            var slot = _answer.Slot;
            if (slot == 0 || slot >= _devices.Length || _ports.Exists(each => each.Slot == slot))
            {
                _isBroken = true;
                return Status.DeviceError;
            }

            port.Slot = slot;
            var device = _devices[slot];
            if (device == null)
            {
                var context = _allocate(UsbDevice.ContextBytes);
                var control = _allocate(ProducerRing.Bytes);
                if (context == null || control == null)
                {
                    context?.Close();
                    control?.Close();
                    return Status.QuotaExceeded;
                }

                device = _devices[slot] = new UsbDevice(slot, context, control);
            }

            device.Context.Span.Clear();
            device.Context.SyncForDevice();
            device.Control.Reset();
            _contexts.Write64((int)slot * 8, device.Context.PhysicalAddress);
            _contexts.SyncForDevice((int)slot * 8, 8);

            _input.Span.Clear();
            _input.Write32(4, 1 | 1 << 1);                      // the slot and the default endpoint
            _input.Write32(_contextBytes, (uint)speed << 20 | 1u << 27);
            _input.Write32(_contextBytes + 4, (uint)port.Number << 16);
            WriteDefaultEndpoint(device, FirstPacketBytes(speed));
            _input.SyncForDevice();
            status = Command(_input.PhysicalAddress, Trb.ControlOf(TrbType.AddressDevice) | slot << 24);
            if (status == Status.Ok)
                Thread.Sleep(RecoveryMilliseconds);
            return status;
        }

        private void WriteDefaultEndpoint(UsbDevice device, uint packetBytes)
        {
            var at = 2 * _contextBytes;
            _input.Write32(at + 4, 3 << 1 | 4 << 3 | packetBytes << 16);    // three tries, a control endpoint
            _input.Write64(at + 8, device.Control.Address | Trb.CycleBit);
            _input.Write32(at + 16, 8);                         // what its transfers have on average
        }

        private static uint FirstPacketBytes(UsbSpeed speed) => speed switch
        {
            UsbSpeed.Low or UsbSpeed.Full => 8,
            UsbSpeed.High => 64,
            _ => 512,
        };

        private Status Describe(RootPort port, UsbSpeed speed)
        {
            var device = _devices[port.Slot]!;
            Status status;
            if (speed == UsbSpeed.Full)
            {
                // Only the device knows how large its packets are, and says so in the first one.
                status = ReadDescriptor(device, 8);
                if (status != Status.Ok)
                    return status;
                uint packet = _data.Span[7];
                if (packet is not (8 or 16 or 32 or 64))
                    return Status.DeviceError;
                if (packet != 8)
                {
                    _input.Span.Clear();
                    _input.Write32(4, 1 << 1);
                    WriteDefaultEndpoint(device, packet);
                    _input.SyncForDevice();
                    status = Command(_input.PhysicalAddress, Trb.ControlOf(TrbType.EvaluateContext) | port.Slot << 24);
                    if (status != Status.Ok)
                        return status;
                }
            }

            status = ReadDescriptor(device, DeviceDescriptorBytes);
            if (status != Status.Ok)
                return status;
            var said = _data.Span;
            _log("port " + port.Number + ": " + Hex(said[9], said[8]) + ":" + Hex(said[11], said[10]) + ", " + (speed switch
            {
                UsbSpeed.Full => "full",
                UsbSpeed.Low => "low",
                UsbSpeed.High => "high",
                UsbSpeed.Super => "super",
                _ => "super-plus",
            }) + " speed");
            return Status.Ok;
        }

        private static string Hex(byte high, byte low)
        {
            const string Digits = "0123456789abcdef";
            return new string(new[] { Digits[high >> 4], Digits[high & 0xF], Digits[low >> 4], Digits[low & 0xF] });
        }

        private Status ReadDescriptor(UsbDevice device, int bytes)
        {
            var status = Read(device, GetDescriptor, DeviceDescriptor << 8, 0, bytes, out var read);
            if (status != Status.Ok)
                return status;
            return read == bytes && _data.Span[0] == DeviceDescriptorBytes && _data.Span[1] == DeviceDescriptor ? Status.Ok : Status.DeviceError;
        }

        // A standard request that has the device send something, into the data page (§4.11.2.2).
        private Status Read(UsbDevice device, byte request, uint value, uint index, int bytes, out int read)
        {
            read = 0;
            _data.Span.Slice(0, bytes).Clear();
            _data.SyncForDevice(0, bytes);
            var setup = FromDevice | (ulong)request << 8 | (ulong)value << 16 | (ulong)index << 32 | (ulong)bytes << 48;
            const uint Immediate = 1 << 6;
            const uint In = 1 << 16;
            const uint OnShort = 1 << 2;
            const uint OnEnd = 1 << 5;
            device.Control.Add(setup, 8, Trb.ControlOf(TrbType.SetupStage) | Immediate | 3 << 16);
            _awaitedData = device.Control.Add(_data.PhysicalAddress, (uint)bytes, Trb.ControlOf(TrbType.DataStage) | In | OnShort);
            _awaitedSlot = device.Slot;
            _left = 0;
            _awaited = device.Control.Add(0, 0, Trb.ControlOf(TrbType.StatusStage) | OnEnd);
            var status = Await(device.Slot, DefaultEndpoint);
            _awaitedSlot = 0;
            // The slot must not be taken from a device while a transfer is under way (§4.6.4). When it is not any more, this fails and that is fine.
            if (status == Status.TimedOut)
                Command(0, Trb.ControlOf(TrbType.StopEndpoint) | DefaultEndpoint << 16 | device.Slot << 24);
            if (status != Status.Ok)
                return status;
            _data.SyncForCpu(0, bytes);
            read = _left <= (uint)bytes ? bytes - (int)_left : 0;
            return Status.Ok;
        }

        private Status Command(ulong parameter, uint control)
        {
            _awaited = _commands.Add(parameter, 0, control);
            var status = Await(0, 0);
            // It still has the command, and with it the memory that belongs to it.
            _isBroken |= status == Status.TimedOut;
            return status;
        }

        // Rings the doorbell for what was added, and waits for how it ends.
        private Status Await(uint slot, uint endpoint)
        {
            _answer = default;
            Interlocked.MemoryBarrier();                        // the entries before the doorbell
            _registers.Write32(_doorbells + slot * 4, endpoint);
            var status = _wait.Until(() =>
            {
                Drain();
                return _isBroken || _answer.Code != CompletionCode.None;
            }, AnswerMilliseconds);
            _awaited = 0;
            if (status != Status.Ok)
                return status;
            return !_isBroken && _answer.Code == CompletionCode.Success ? Status.Ok : Status.DeviceError;
        }

        // Gives the port's slot back, and with it whatever its endpoint still had to do.
        private void Release(RootPort port)
        {
            var slot = port.Slot;
            port.Slot = 0;
            if (slot == 0 || _isBroken)
                return;
            if (Command(0, Trb.ControlOf(TrbType.DisableSlot) | slot << 24) != Status.Ok && _answer.Code != CompletionCode.SlotNotEnabled)
            {
                _isBroken = true;
                return;
            }

            _contexts.Write64((int)slot * 8, 0);
            _contexts.SyncForDevice((int)slot * 8, 8);
        }

        // Every event there is, at most a whole ring of them.
        private void Drain()
        {
            var state = ReadOperational(StatusAt);
            _isBroken |= state == Gone || (state & (Halted | HostError | ControllerError)) != 0;
            if (_isBroken)
                return;
            if ((state & EventInterrupt) != 0)
                WriteOperational(StatusAt, EventInterrupt);
            _registers.Write32(_runtime + ManagementAt, InterruptEnabled | InterruptPending);
            var isAny = false;
            for (var i = 0; i < EventRing.Entries && _events.TryTake(out var found); i++)
            {
                isAny = true;
                Take(found);
            }

            if (isAny || (state & EventInterrupt) != 0)
                WriteAddress(_runtime + DequeueAt, _events.Next | HandlerBusy);
        }

        private void Take(in Trb found)
        {
            switch (found.Type)
            {
                case TrbType.PortStatusChange:
                    // Not every number needs to have a port.
                    var port = found.Port;
                    var changed = _ports.Find(each => each.Number == (int)port);
                    if (changed != null)
                        changed.IsChanged = true;
                    break;
                case TrbType.CommandCompletion:
                    if (_awaited == 0 || _awaitedSlot != 0 || found.Parameter != _awaited || found.Code == CompletionCode.None)
                        _isBroken = true;
                    else
                        _answer = found;
                    break;
                case TrbType.TransferEvent:
                    // One of a device that was given up may still come.
                    if (_awaited == 0 || _awaitedSlot == 0 || found.Slot != _awaitedSlot || found.Endpoint != DefaultEndpoint)
                        break;
                    if (found.Code == CompletionCode.ShortPacket && found.Parameter == _awaitedData)
                        _left = found.Left;                     // and the end is still to come
                    else if (found.Code != CompletionCode.Success || found.Parameter == _awaited)
                        _answer = found.Code == CompletionCode.None ? new Trb(0, 0xFFu << 24, 0) : found;
                    break;
                case TrbType.HostControllerEvent:
                    // The ring was full: nobody knows what was lost.
                    foreach (var each in _ports)
                        each.IsChanged = true;
                    break;
            }
        }

        private uint ReadPort(RootPort port) => ReadOperational(PortsAt + (ulong)(port.Number - 1) * PortStride);

        // With `bits` set, of those that do something when they are written.
        private void WritePort(RootPort port, uint value, uint bits) => WriteOperational(PortsAt + (ulong)(port.Number - 1) * PortStride, value & Kept | bits);

        private uint ReadOperational(ulong at) => _registers.Read32(_operational + at);

        private void WriteOperational(ulong at, uint value) => _registers.Write32(_operational + at, value);

        private void WriteAddress(ulong at, ulong value)
        {
            _registers.Write32(at, (uint)value);
            _registers.Write32(at + 4, (uint)(value >> 32));
        }

        /// <summary>What the port says of a device's speed (§7.2.2.1.1).</summary>
        private enum UsbSpeed : uint
        {
            Full = 1,
            Low = 2,
            High = 3,
            Super = 4,
        }

        /// <summary>Where the controller's registers are, and what it has.</summary>
        private sealed class Layout
        {
            private const int MaxExtended = 64;

            public ulong Operational { get; private set; }

            public ulong Runtime { get; private set; }

            public ulong Doorbells { get; private set; }

            public int ContextBytes { get; private set; }

            public bool Has64BitAddresses { get; private set; }

            public int Slots { get; private set; }

            public int Scratchpads { get; private set; }

            public List<RootPort> Ports { get; } = new List<RootPort>();

            public static Status Read(RegisterBlock registers, out Layout? layout)
            {
                layout = null;
                if (registers.Length < LeastCapabilityBytes || registers.Read32(LengthAt) == Gone)
                    return Status.InvalidArgument;
                var structure1 = registers.Read32(Structure1At);
                var structure2 = registers.Read32(Structure2At);
                var capabilities = registers.Read32(Capabilities1At);
                var slots = (int)(structure1 & 0xFF);
                var ports = structure1 >> 24;
                var found = new Layout
                {
                    Operational = registers.Read32(LengthAt) & 0xFF,
                    Doorbells = registers.Read32(DoorbellOffsetAt) & ~3u,
                    Runtime = registers.Read32(RuntimeOffsetAt) & ~0x1Fu,
                    ContextBytes = (capabilities & 1 << 2) != 0 ? 64 : 32,
                    Has64BitAddresses = (capabilities & 1) != 0,
                    Slots = slots < MaxSlots ? slots : MaxSlots,
                    Scratchpads = (int)((structure2 >> 21 & 0x1F) << 5 | structure2 >> 27),
                };
                if (slots == 0 || ports == 0 || found.Operational < LeastCapabilityBytes || found.Operational % 4 != 0 || found.Operational + PortsAt + ports * PortStride > registers.Length
                    || found.Runtime + RuntimeBytes > registers.Length || found.Doorbells + (ulong)(slots + 1) * 4 > registers.Length)
                    return Status.InvalidArgument;
                if ((registers.Read32(found.Operational + PageSizeAt) & 1) == 0)
                    return Status.NotImplemented;
                foreach (var at in Extended(registers))
                {
                    var head = registers.Read32(at);
                    if ((head & 0xFF) != SupportedProtocol || at + 16 > registers.Length)
                        continue;
                    var range = registers.Read32(at + 8);
                    var first = range & 0xFF;
                    var count = range >> 8 & 0xFF;
                    for (var number = first; number != 0 && number < first + count && number <= ports; number++)
                    {
                        if (!found.Ports.Exists(port => port.Number == (int)number))
                            found.Ports.Add(new RootPort((int)number, head >> 24 >= 3, registers.Read32(at + 12) & 0x1F));
                    }
                }

                layout = found;
                return found.Ports.Count == 0 ? Status.NotImplemented : Status.Ok;
            }

            /// <summary>Where each extended capability is (§7). The list is the controller's, and may lead anywhere.</summary>
            public static List<ulong> Extended(RegisterBlock registers)
            {
                var found = new List<ulong>();
                var at = (ulong)(registers.Read32(Capabilities1At) >> 16) * 4;
                while (at != 0 && at + 8 <= registers.Length && found.Count < MaxExtended)
                {
                    found.Add(at);
                    var next = (ulong)(registers.Read32(at) >> 8 & 0xFF) * 4;
                    if (next == 0)
                        break;
                    at += next;
                }

                return found;
            }
        }
    }
}
