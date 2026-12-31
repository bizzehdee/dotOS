#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using DotOS.Abi;
using DotOS.Drivers.Block;
using DotOS.Drivers.Usb.Host;
using DotOS.Interfaces;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Usb.Xhci
{
    /// <summary>
    /// An xHCI host controller (#81; xHCI 1.2c) and its own ports; the devices are in <see cref="UsbDevices"/>. One thread does everything
    /// (<see cref="Run"/>), one command at a time, while transfers go on beside it. A command that never ends, or an event that makes no
    /// sense, has the controller reset and set up again: only then is the memory that it was given the driver's again.
    /// </summary>
    internal sealed class XhciController
    {
        // Operational registers, after those (§5.4).
        private const ulong CommandAt = 0x00;
        private const ulong StatusAt = 0x04;
        private const ulong CommandRingAt = 0x18;
        private const ulong ContextArrayAt = 0x30;
        private const ulong ConfigureAt = 0x38;
        public const ulong PortsAt = 0x400;
        public const ulong PortStride = 0x10;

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
        public const ulong RuntimeBytes = 0x40;
        private const uint InterruptPending = 1;
        private const uint InterruptEnabled = 1 << 1;
        private const uint ModerationInterval = 160;            // 40 µs, in units of 250 ns
        private const ulong HandlerBusy = 1 << 3;

        // A port (§5.4.8).
        private const uint Connected = 1;
        private const uint Enabled = 1 << 1;
        private const uint PortReset = 1 << 4;
        private const int LinkShift = 5;
        private const uint LinkMask = 0xF;
        private const uint LinkOn = 0;
        private const uint LinkSuspended = 3;
        private const uint LinkInactive = 6;
        private const uint LinkCompliance = 10;
        private const uint LinkResume = 15;
        private const uint LinkWrite = 1 << 16;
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
        private const uint SmiEnables = 1 | 1 << 4 | 7 << 13;
        private const uint SmiEvents = 7u << 29;

        private const int PageBytes = 4096;
        private const int ScratchpadsAt = PageBytes / 2;        // their addresses, in the page with the event ring's table
        private const int MaxScratchpads = (PageBytes - ScratchpadsAt) / 8;

        private const int FirmwareMilliseconds = 1_000;
        private const int HaltMilliseconds = 100;
        private const int ResetMilliseconds = 5_000;
        private const int AnswerMilliseconds = 5_000;
        private const int PortMilliseconds = 1_000;
        private const int SteadyMilliseconds = 100;             // how long a new connection has to last (USB 2.0 §7.1.7.3)
        private const int SuspendMilliseconds = 100;            // it takes 10 at most (§4.15.1)
        private const int ResumeMilliseconds = 20;              // how long a USB 2 device is told to wake (USB 2.0 §7.1.7.7)
        private const int RecoveryMilliseconds = 10;            // after a reset (USB 2.0 §7.1.7.5) and an address (§9.2.6.3: 2)
        private const int PowerMilliseconds = 20;
        private const int LookMilliseconds = 1_000;
        private const int MaxFailures = 3;

        private readonly RegisterBlock _registers;
        private readonly CompletionWait _wait;
        private readonly IUsbHost _host;
        private readonly ulong _operational;
        private readonly ulong _runtime;
        private readonly ulong _doorbells;
        private readonly List<RootPort> _ports;
        private readonly DmaBuffer _contexts;                   // where the scratchpads and the devices' contexts are
        private readonly ulong _scratchpads;                    // where their addresses are; 0 without any
        private readonly ProducerRing _commands;
        private readonly EventRing _events;
        private readonly XhciSlots _slots;
        private readonly UsbDevices _devices;
        private readonly Gate _gate = new Gate();
        private readonly Queue<Action> _posted = new Queue<Action>();     // under the gate
        private readonly Queue<Action> _later = new Queue<Action>();
        private int _resets;
        private volatile bool _isAsleep;
        private ulong _awaited;                                 // the command's address, or 0

        private XhciController(RegisterBlock registers, IUsbHost host, CompletionWait wait, XhciLayout layout, DmaPages pages, DmaBuffer[] own)
        {
            _registers = registers;
            _host = host;
            _wait = wait;
            _operational = layout.Operational;
            _runtime = layout.Runtime;
            _doorbells = layout.Doorbells;
            _ports = layout.Ports;
            _contexts = own[0];
            _commands = new ProducerRing(own[1]);
            _events = new EventRing(own[2], own[3]);
            _scratchpads = layout.Scratchpads == 0 ? 0 : own[3].PhysicalAddress + ScratchpadsAt;
            _slots = new XhciSlots(this, host, pages, own[0], own[4], layout.ContextBytes, layout.Slots);
            _devices = _slots.Devices;
        }

        /// <summary>The controller has to be reset: until then it has all the memory that it was given.</summary>
        public bool IsBroken { get; set; }

        /// <summary>What it said of the last command.</summary>
        public Trb Answer { get; private set; }

        /// <summary>
        /// Checks what the controller can do, without waiting for it. <see cref="Status.NotImplemented"/> when it does not take 4 KiB pages, or
        /// wants more memory for itself than there is.
        /// </summary>
        public static Status Open(RegisterBlock registers, IUsbHost host, CompletionWait wait, out XhciController? controller)
        {
            controller = null;
            var status = XhciLayout.Read(registers, out var layout);
            if (status != Status.Ok)
                return status;
            if (layout!.Scratchpads > MaxScratchpads)
                return Status.NotImplemented;
            var pages = new DmaPages(bytes => host.Allocate(bytes, !layout.Has64BitAddresses));
            var own = new DmaBuffer[5 + layout.Scratchpads];
            for (var i = 0; i < own.Length; i++)
            {
                var page = pages.Take();
                if (page == null)
                    return Status.QuotaExceeded;
                own[i] = page;
                page.Span.Clear();
            }

            for (var i = 0; i < layout.Scratchpads; i++)
                own[3].Write64(ScratchpadsAt + i * 8, own[5 + i].PhysicalAddress);
            own[3].SyncForDevice();
            controller = new XhciController(registers, host, wait, layout, pages, own);
            return Status.Ok;
        }

        /// <summary>From any thread: has the worker do it soon, also while it waits for something. It must not wait itself. Whoever posts wakes the worker.</summary>
        public void Post(Action what)
        {
            _gate.Enter();
            _posted.Enqueue(what);
            _gate.Exit();
            _host.Wake();
        }

        /// <summary>The worker: once it is not in the middle of something else, in order.</summary>
        public void Later(Action what) => _later.Enqueue(what);

        public void Cancel() => _wait.Cancel();

        /// <summary>
        /// From any thread, before the machine sleeps (#109): once the worker is not in the middle of something, it stops the controller and calls
        /// <paramref name="isAsleep"/>. From then on nothing touches the controller until <see cref="WakeUp"/>.
        /// </summary>
        public void Sleep(Action isAsleep)
        {
            _isAsleep = true;
            Post(() => Later(() => Rest(isAsleep)));
        }

        /// <summary>From any thread: the controller is set up again, and then looks for each device where it was.</summary>
        public void WakeUp()
        {
            _isAsleep = false;
            _host.Wake();
        }

        private void Rest(Action isAsleep)
        {
            _devices.Remember();
            if (!IsBroken)
            {
                WriteOperational(CommandAt, ReadOperational(CommandAt) & ~(RunBit | InterruptsOn));
                _wait.Poll(() => (ReadOperational(StatusAt) & Halted) != 0, HaltMilliseconds);
                // What still ended.
                for (var i = 0; i < EventRing.Entries && _events.TryTake(out var found); i++)
                    Take(found);
            }

            isAsleep();
            while (_isAsleep && !_wait.IsCancelled)
                _wait.Idle(LookMilliseconds);
            if (_wait.IsCancelled || IsBroken)
                return;
            TakeFromFirmware();
            IsBroken = !SetUp(keepsDevices: true);
        }

        /// <summary>After <see cref="Run"/> has returned: it takes its hands off all memory.</summary>
        public void Stop(bool surprise)
        {
            if (surprise)
                return;
            WriteOperational(CommandAt, 0);
            CompletionWait.PollStopping(() => (ReadOperational(StatusAt) & Halted) != 0, HaltMilliseconds);
        }

        /// <summary>Until it is cancelled, or the controller does not work any more. Then nobody has any of its devices.</summary>
        public void Run()
        {
            Work();
            _devices.Forget();
            TakePosted();
        }

        private void Work()
        {
            TakeFromFirmware();
            while (!_wait.IsCancelled)
            {
                var isUp = SetUp();
                if (isUp)
                    _host.Log(_ports.Count + (_ports.Count == 1 ? " port" : " ports"));
                if (isUp && Serve() || _wait.IsCancelled)
                    return;
                if (_resets++ == MaxFailures)
                {
                    _host.Log("the controller does not work and is not used any more");
                    Stop(surprise: false);
                    return;
                }

                _host.Log("the controller " + (isUp ? "failed" : "did not start") + "; resetting it");
            }
        }

        // The firmware may use it for its own keyboard until it is asked not to (§4.22.1).
        private void TakeFromFirmware()
        {
            foreach (var at in XhciLayout.Extended(_registers))
            {
                if ((_registers.Read32(at) & 0xFF) != LegacySupport)
                    continue;
                _registers.Write8(at + 3, 1);
                if (!_wait.Poll(() => (_registers.Read8(at + 2) & 1) == 0, FirmwareMilliseconds) && !_wait.IsCancelled)
                {
                    _host.Log("the firmware does not let go of the controller; taking it");
                    _registers.Write8(at + 2, 0);
                }

                _registers.Write32(at + 4, _registers.Read32(at + 4) & ~SmiEnables | SmiEvents);
            }
        }

        /// <param name="keepsDevices">They are looked for again.</param>
        private bool SetUp(bool keepsDevices = false)
        {
            WriteOperational(CommandAt, ReadOperational(CommandAt) & ~(RunBit | InterruptsOn));
            _wait.Poll(() => (ReadOperational(StatusAt) & Halted) != 0, HaltMilliseconds);
            if (ReadOperational(StatusAt) == Gone)
                return false;
            WriteOperational(CommandAt, ResetController);
            Thread.Sleep(1);
            if (!_wait.Poll(() => (ReadOperational(CommandAt) & ResetController) == 0 && (ReadOperational(StatusAt) & NotReady) == 0, ResetMilliseconds))
                return false;

            IsBroken = false;
            if (keepsDevices)
            {
                _devices.Lose();
            }
            else
            {
                _later.Clear();
                _devices.Forget();
            }

            _contexts.Write64(0, _scratchpads);
            _contexts.SyncForDevice(0, 8);
            _commands.Reset();
            _events.Reset();
            foreach (var port in _ports)
            {
                port.IsPostponed = false;
                port.IsChanged = true;
                port.IsAsBefore = port.Failures != 0;
            }

            _host.WasReset();
            WriteOperational(ConfigureAt, (uint)_devices.SlotCount);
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
        private bool Serve()
        {
            while (true)
            {
                Drain();
                if (_wait.IsCancelled)
                    return true;
                if (IsBroken)
                    return false;
                if (_later.TryDequeue(out var what))
                {
                    what();
                    continue;
                }

                _devices.CheckReservation();
                var port = _ports.Find(each => each.IsChanged);
                if (port != null)
                {
                    Look(port);
                    continue;
                }

                _devices.LookForIdle();
                if (IsBroken || _later.Count != 0 || _ports.Exists(each => each.IsChanged))
                    continue;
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
                IsBroken = true;
                return;
            }

            WritePort(port, value, value & AllChanges);
            // Read again: what came between the two has no event of its own, as its change was acknowledged with the others (§4.19.2).
            value = (value & AllChanges) | ReadPort(port);
            var isConnected = (value & Connected) != 0;
            if (port.Device is { IsLost: false } && (!isConnected || (value & (ConnectionChange | Enabled)) != Enabled || port.NeedsReset))
            {
                _host.Log("port " + port.Number + ": the device is gone");
                _devices.Release(port.Device);
            }

            if ((value & ConnectionChange) != 0)
            {
                // After a reset every device looks newly plugged in: one that brings the controller down must not get to do so for ever.
                port.Failures = port.IsAsBefore ? port.Failures : 0;
                port.IsAsBefore = false;
            }

            if (port.Device is { IsLost: true } lost)
            {
                port.IsPostponed = _devices.IsReserved;
                if (port.IsPostponed)
                    return;
                TryReturn(port, lost);
                return;
            }

            // A link that did not come up is not connected, and only a warm reset helps it (§4.19.1.2).
            var isStuck = port.NeedsReset || (port.IsUsb3 && (value >> LinkShift & LinkMask) is LinkInactive or LinkCompliance);
            port.NeedsReset = false;
            if (IsBroken || port.Device != null || (!isConnected && !isStuck) || port.Failures == MaxFailures)
                return;

            if (_devices.IsReserved)
            {
                port.IsPostponed = true;
                return;
            }

            var status = BringUp(port, isStuck);
            if (status == Status.Ok || status == Status.DeviceRemoved)
                return;
            port.Failures++;
            port.IsChanged = port.Failures < MaxFailures;
            _host.Log("port " + port.Number + ": the device does not work: " + ((ulong)status).ToString() + (port.IsChanged ? "; trying again" : "; leaving it alone"));
        }

        // It has just got its power back, and is not connected at once. Another one in its place is brought up as such afterwards.
        private void TryReturn(RootPort port, UsbDevice lost)
        {
            var status = Status.DeviceRemoved;
            for (var i = 0; i < MaxFailures && status != Status.Ok && !IsBroken && !_wait.IsCancelled; i++)
            {
                _wait.Poll(() =>
                {
                    Drain();
                    return IsBroken || (ReadPort(port) & Connected) != 0;
                }, PortMilliseconds);
                if (IsBroken)
                    return;
                port.IsChanged = false;
                var value = ReadPort(port);
                WritePort(port, value, value & AllChanges);
                if ((value & Connected) == 0)
                    break;
                status = BringUp(port, isStuck: i != 0, lost);
                // One that said what it is, and is another.
                if (status == Status.DeviceError)
                    break;
            }

            if (status == Status.Ok || IsBroken || _wait.IsCancelled)
                return;
            _host.Log("port " + port.Number + ": the device is gone");
            _devices.Release(lost);
            port.IsChanged = true;
        }

        // DeviceRemoved when something else happens at the port, which is looked at then.
        private Status BringUp(RootPort port, bool isStuck, UsbDevice? lost = null)
        {
            var isMoving = _wait.Poll(() =>
            {
                Drain();
                return port.IsChanged || IsBroken;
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
                    return IsBroken || (ReadPort(port) & (ResetChange | WarmResetChange)) != 0 && (ReadPort(port) & PortReset) == 0;
                }, PortMilliseconds);
                value = ReadPort(port);
                if (IsBroken || (value & Connected) == 0)
                    return isStuck && !IsBroken ? Status.DeviceError : Status.DeviceRemoved;
                WritePort(port, value, ResetChange | WarmResetChange);
                if (!isDone || (value & Enabled) == 0)
                    return isDone ? Status.DeviceError : Status.TimedOut;
                Thread.Sleep(RecoveryMilliseconds);
            }

            var speed = (UsbSpeed)(value >> SpeedShift & 0xF);
            UsbDevice? device = lost;
            var status = lost != null ? _devices.Return(lost, speed) : _devices.Attach(port, null, (uint)port.Number, speed, out device);
            port.Device = device;
            if (status == Status.Ok)
                return status;
            // Off, so that it does not answer in another's place while that one has no address (USB 2.0 §9.1.1.2).
            value = ReadPort(port);
            if (!port.IsUsb3 && !IsBroken && (value & Enabled) != 0)
                WritePort(port, value, Enabled);
            // It may only have been pulled out.
            return (ReadPort(port) & (Connected | ConnectionChange)) == Connected ? status : Status.DeviceRemoved;
        }

        /// <summary>
        /// Suspends what is on the port (§4.15.1), whose endpoints are stopped. False when it is not to be: something happened there, or the link does not
        /// go down. Then <see cref="Resume"/> puts it right.
        /// </summary>
        public bool Suspend(RootPort port)
        {
            var value = ReadPort(port);
            if (port.IsChanged || (value & (Enabled | AllChanges)) != Enabled || (value >> LinkShift & LinkMask) >= LinkSuspended)
                return false;
            WritePort(port, value, LinkWrite | LinkSuspended << LinkShift);
            return IsLinkSoon(port, LinkSuspended, SuspendMilliseconds);
        }

        /// <summary>Wakes it (§4.15.2.2). When it does not come, the port is looked at next, and brought up anew if something is there.</summary>
        public bool Resume(RootPort port)
        {
            var value = ReadPort(port);
            if ((value & Enabled) != 0 && (value >> LinkShift & LinkMask) != LinkOn)
            {
                if (!port.IsUsb3)
                {
                    WritePort(port, value, LinkWrite | LinkResume << LinkShift);
                    Thread.Sleep(ResumeMilliseconds);
                }

                WritePort(port, ReadPort(port), LinkWrite | LinkOn << LinkShift);
            }

            if ((value & Enabled) != 0 && IsLinkSoon(port, LinkOn, PortMilliseconds))
            {
                Recover();
                return true;
            }

            port.IsChanged = true;
            port.NeedsReset = (ReadPort(port) & Connected) != 0;
            return false;
        }

        private bool IsLinkSoon(RootPort port, uint link, int milliseconds)
        {
            var isThere = _wait.Poll(() =>
            {
                Drain();
                return IsBroken || (ReadPort(port) >> LinkShift & LinkMask) == link;
            }, milliseconds);
            return isThere && !IsBroken && (ReadPort(port) & Enabled) != 0;
        }

        /// <summary>The ports that had to wait for a hub's driver.</summary>
        public void LookAtPostponed()
        {
            foreach (var port in _ports)
            {
                port.IsChanged |= port.IsPostponed;
                port.IsPostponed = false;
            }
        }

        /// <summary>After a reset or an address, the device may take its time.</summary>
        public void Recover() => Thread.Sleep(RecoveryMilliseconds);

        /// <summary>The entries that are in the slot's ring by now are the controller's to see to.</summary>
        public void Ring(uint slot, uint endpoint) => _registers.Write32(_doorbells + slot * 4, endpoint);

        /// <summary>Gives a command and waits for how it ends. Whatever transfers and devices do meanwhile goes on.</summary>
        public Status Command(ulong parameter, uint control)
        {
            Answer = default;
            _awaited = _commands.Add(parameter, 0, control);
            Interlocked.MemoryBarrier();                        // the entry before the doorbell
            Ring(0, 0);
            var status = WaitFor(() => Answer.Code != CompletionCode.None);
            _awaited = 0;
            // It still has the command, and with it the memory that belongs to it.
            IsBroken |= status == Status.TimedOut;
            if (status != Status.Ok)
                return status;
            return Answer.Code == CompletionCode.Success ? Status.Ok : Status.DeviceError;
        }

        /// <summary><see cref="Status.DeviceError"/> when the controller breaks down meanwhile.</summary>
        public Status WaitFor(Func<bool> isDone)
        {
            var status = _wait.Until(() =>
            {
                Drain();
                return IsBroken || isDone();
            }, AnswerMilliseconds);
            return status == Status.Ok && IsBroken ? Status.DeviceError : status;
        }

        // Every event there is, at most a whole ring of them.
        private void Drain()
        {
            TakePosted();
            var state = ReadOperational(StatusAt);
            IsBroken |= state == Gone || (state & (Halted | HostError | ControllerError)) != 0;
            if (IsBroken)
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

        private void TakePosted()
        {
            while (true)
            {
                _gate.Enter();
                var isAny = _posted.TryDequeue(out var what);
                _gate.Exit();
                if (!isAny)
                    return;
                what!();
            }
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
                    if (_awaited == 0 || found.Parameter != _awaited || found.Code == CompletionCode.None)
                        IsBroken = true;
                    else
                        Answer = found;
                    break;
                case TrbType.TransferEvent:
                    _slots.Take(found);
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
    }
}
