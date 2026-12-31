#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;

namespace DotOS.Drivers.Usb.Hub
{
    /// <summary>
    /// One hub (#82; USB 2.0 chapter 11, USB 3.2 chapter 10): its ports get power, and whatever comes on them is reset and handed to the bus.
    /// What the hub says is untrusted: it can waste this driver's time, and the bus checks what comes of it.
    /// </summary>
    internal sealed class UsbHub
    {
        private const byte ToHub = 0x20;
        private const byte FromHub = 0xA0;
        private const byte ToPort = 0x23;
        private const byte FromPort = 0xA3;
        private const byte GetStatus = 0;
        private const byte ClearFeature = 1;
        private const byte SetFeature = 3;
        private const byte GetDescriptor = 6;
        private const byte SetHubDepth = 12;
        private const uint HubDescriptor = 0x29;
        private const uint SuperHubDescriptor = 0x2A;
        private const int HubDescriptorBytes = 7;               // as much as is used
        private const byte EndpointDescriptor = 5;

        private const uint PortReset = 4;                       // features (USB 2.0 table 11-17)
        private const uint PortPower = 8;
        private const uint PortWarmReset = 28;                  // USB 3.2 table 10-9

        private const uint Connected = 1;                       // of a port's status, and of its changes
        private const uint Enabled = 1 << 1;
        private const uint OverCurrent = 1 << 3;
        private const uint Resetting = 1 << 4;
        private const uint WarmReset = 1 << 5;
        private const int LinkShift = 5;                        // of a USB 3 port's state
        private const uint LinkInactive = 6;
        private const uint LinkCompliance = 10;
        private const uint LowSpeed = 1 << 9;
        private const uint HighSpeed = 1 << 10;

        private const uint AllChanges = 0x1F;
        private const uint AllSuperChanges = 0xF9;

        private const int LeastPowerMilliseconds = 100;
        private const int SteadyMilliseconds = 100;             // how long a new connection has to last (USB 2.0 §7.1.7.3)
        private const int ResetMilliseconds = 1_000;
        private const int ConnectMilliseconds = 1_000;          // for a device whose power is back
        private const int LookMilliseconds = 10;
        private const int RecoveryMilliseconds = 10;            // §7.1.7.5
        private const int IdleMilliseconds = 10_000;
        private const int MaxFailures = 3;
        private const int MaxPacket = 1024;

        private readonly UsbLink _link;
        private readonly Action<string> _log;
        private readonly bool _isSuper;
        private byte _endpoint;
        private int _packet;
        private int _powerMilliseconds;
        private Port[] _ports = new Port[0];                    // from 1

        public UsbHub(UsbLink link, Action<string> log)
        {
            _link = link;
            _log = log;
            _isSuper = link.Speed >= UsbSpeed.Super;
        }

        /// <summary>Until the hub is gone, or the link is cancelled, or it does not work.</summary>
        public void Run()
        {
            var status = SetUp();
            if (status == Status.Ok)
            {
                _log((_ports.Length - 1) + (_ports.Length == 2 ? " port" : " ports"));
                status = Work();
            }

            if (!_link.IsOver)
                _log("the hub does not work: " + ((ulong)status).ToString());
        }

        private Status SetUp()
        {
            if (!FindEndpoint())
                return Status.DeviceError;
            // A USB 3 hub has to know how far away it is before it takes part in anything (USB 3.2 §10.16.2.9).
            var status = _isSuper ? _link.Send(ToHub, SetHubDepth, _link.Depth, 0) : Status.Ok;
            byte[] said = new byte[0];
            if (status == Status.Ok)
                status = _link.Read(FromHub, GetDescriptor, (_isSuper ? SuperHubDescriptor : HubDescriptor) << 8, 0, HubDescriptorBytes, out said);
            if (status != Status.Ok)
                return status;
            if (said.Length < HubDescriptorBytes || said[1] != (_isSuper ? SuperHubDescriptor : HubDescriptor) || said[2] == 0)
                return Status.DeviceError;
            uint ports = said[2];
            var thinkTime = (uint)said[3] >> 5 & 3;
            status = _link.AskBus(bus => bus.SetHub(ports, _isSuper ? 0 : thinkTime));
            if (status != Status.Ok)
                return status;
            _ports = new Port[ports + 1];
            for (var i = 1u; i <= ports; i++)
                _ports[i] = new Port(i);
            var delay = said[5] * 2;
            _powerMilliseconds = delay < LeastPowerMilliseconds ? LeastPowerMilliseconds : delay;
            return TurnPortsOn();
        }

        private Status TurnPortsOn()
        {
            for (var i = 1u; i < _ports.Length; i++)
            {
                if (!_link.IsOver && _link.Send(ToPort, SetFeature, PortPower, i) != Status.Ok)
                    _log("port " + i + " gets no power");
            }

            return _link.Pause(_powerMilliseconds);
        }

        // The machine slept (#109), and the bus has found the hub again. It keeps what was on each port until it hears what is there now.
        private void SetUpAgain()
        {
            if (_isSuper)
                _link.Send(ToHub, SetHubDepth, _link.Depth, 0);
            TurnPortsOn();
            for (var i = 1; i < _ports.Length; i++)
            {
                var port = _ports[i];
                port.WasAttached |= port.IsAttached;
                port.IsAttached = false;
                port.IsChanged = true;
                port.Failures = port.Refusals = 0;
            }
        }

        // The one that says which ports have changed.
        private bool FindEndpoint()
        {
            var all = _link.Descriptors;
            for (var at = 0; at + 7 <= all.Length && all[at] != 0; at += all[at])
            {
                var packet = (all[at + 4] | all[at + 5] << 8) & 0x7FF;
                if (all[at] < 7 || all[at + 1] != EndpointDescriptor || (all[at + 2] & 0x80) == 0 || (all[at + 3] & 3) != 3 || packet == 0 || packet > MaxPacket)
                    continue;
                _endpoint = all[at + 2];
                _packet = packet;
                return true;
            }

            return false;
        }

        private Status Work()
        {
            var failures = 0;
            var watch = 0UL;
            while (true)
            {
                if (_link.Rest())
                    SetUpAgain();
                while (_link.TryTake(out var ended))
                {
                    if (ended!.Transfer != watch)
                        continue;
                    watch = 0;
                    if (ended.Result == Status.Ok)
                    {
                        failures = 0;
                        Mark(ended.Data);
                        continue;
                    }

                    if (++failures > MaxFailures)
                        return ended.Result;
                    _link.ClearHalt(_endpoint);
                    MarkAll();
                }

                // Before the ports are looked at, so that nothing falls between.
                if (watch == 0)
                {
                    var status = _link.Begin(_endpoint, _packet, null, out watch);
                    if (status != Status.Ok)
                        return status;
                }

                Port? next = null;
                for (var i = _ports.Length - 1; i > 0; i--)
                    next = _ports[i].IsChanged ? _ports[i] : next;
                if (next != null)
                {
                    next.IsChanged = false;
                    var status = Look(next);
                    if (_link.IsOver)
                        return Status.DeviceRemoved;
                    if (status != Status.Ok && ++next.Failures < MaxFailures)
                    {
                        next.IsChanged = true;
                    }
                    else if (status != Status.Ok && next.WasAttached)
                    {
                        // Nobody waits any more for what was on it.
                        next.WasAttached = false;
                        _link.AskBus(bus => bus.DetachPort(next.Number));
                    }

                    continue;
                }

                if (_link.Wait(IdleMilliseconds) != Status.Ok)
                    return Status.DeviceRemoved;
            }
        }

        // A bit for each port, the first for the hub itself.
        private void Mark(ReadOnlySpan<byte> changed)
        {
            if (changed.Length != 0 && (changed[0] & 1) != 0)
                AcknowledgeHub();
            for (var i = 1; i < _ports.Length && i / 8 < changed.Length; i++)
                _ports[i].IsChanged |= (changed[i / 8] & 1 << i % 8) != 0;
        }

        private void MarkAll()
        {
            for (var i = 1; i < _ports.Length; i++)
                _ports[i].IsChanged = true;
        }

        // Anything but Ok when the hub does not do as it is told.
        private Status Look(Port port)
        {
            var status = Read(port, out var state, out var changes);
            if (status == Status.Ok)
                status = Acknowledge(port, changes);
            // Read again: what came between the two is not announced, as its change was acknowledged with the others.
            if (status == Status.Ok && changes != 0)
            {
                var before = changes;
                status = Read(port, out state, out changes);
                changes |= before;
            }

            if (status != Status.Ok)
                return status;
            if ((changes & OverCurrent) != 0)
            {
                _log("port " + port.Number + ((state & OverCurrent) != 0 ? ": what is on it takes too much power" : ": has power again"));
                // The hub has turned it off (USB 2.0 §11.12.5).
                if ((state & OverCurrent) == 0)
                    _link.Send(ToPort, SetFeature, PortPower, port.Number);
            }

            if ((changes & Connected) != 0)
                port.Refusals = 0;
            if (port.IsAttached && ((changes & Connected) != 0 || (state & (Connected | Enabled)) != (Connected | Enabled)))
            {
                port.IsAttached = false;
                status = _link.AskBus(bus => bus.DetachPort(port.Number));
                if (status != Status.Ok)
                    return status;
            }

            for (var waited = 0; port.WasAttached && !IsThere(state) && waited < ConnectMilliseconds; waited += LookMilliseconds)
            {
                status = _link.Pause(LookMilliseconds);
                if (status == Status.Ok)
                    status = Read(port, out state, out _);
                if (status != Status.Ok)
                    return status;
            }

            if (port.WasAttached && !IsThere(state))
            {
                port.WasAttached = false;
                return _link.AskBus(bus => bus.DetachPort(port.Number));
            }

            if (!IsThere(state) || port.IsAttached || port.Refusals == MaxFailures)
                return Status.Ok;
            // It is steady when nothing changes for a while; what does is seen again.
            status = _link.Pause(SteadyMilliseconds);
            if (status == Status.Ok)
                status = Read(port, out state, out changes);
            if (status != Status.Ok)
                return status;
            if ((changes & Connected) != 0 || !IsThere(state))
            {
                port.IsChanged = true;
                return Status.Ok;
            }

            return BringUp(port);
        }

        private Status BringUp(Port port)
        {
            while (true)
            {
                var status = _link.AskBus(bus => bus.ReserveAddress(port.Number));
                if (status != Status.Ok)
                    return status;
                status = Reset(port, out var speed);
                if (status == Status.Ok)
                    status = _link.AskBus(bus => bus.AttachPort(port.Number, speed));
                if (status == Status.Ok)
                {
                    port.IsAttached = true;
                    port.WasAttached = false;
                    port.Failures = 0;
                    return Status.Ok;
                }

                if (_link.IsOver)
                    return Status.DeviceRemoved;
                // Then it was only not the one from before the sleep.
                var isOther = port.WasAttached;
                port.WasAttached = false;
                _link.AskBus(bus => bus.DetachPort(port.Number));
                var isRead = Read(port, out var state, out var changes) == Status.Ok;
                if (!isRead || (changes & Connected) != 0 || !IsThere(state))
                {
                    // It was only pulled out.
                    port.IsChanged = true;
                    return isRead ? Status.Ok : Status.DeviceError;
                }

                if (isOther)
                    continue;
                port.Refusals++;
                _log("port " + port.Number + ": the device does not work: " + ((ulong)status).ToString() + (port.Refusals < MaxFailures ? "; trying again" : "; leaving it alone"));
                if (port.Refusals == MaxFailures)
                    return Status.Ok;
            }
        }

        private Status Reset(Port port, out UsbSpeed speed)
        {
            speed = UsbSpeed.None;
            var status = Read(port, out var state, out _);
            // A USB 3 port comes on by itself; when that went wrong, the link is set up anew.
            if (status == Status.Ok && (!_isSuper || (state & Enabled) == 0 || port.Refusals != 0))
            {
                status = _link.Send(ToPort, SetFeature, _isSuper ? PortWarmReset : PortReset, port.Number);
                for (var waited = 0; status == Status.Ok; waited += LookMilliseconds)
                {
                    status = _link.Pause(LookMilliseconds);
                    var changes = 0u;
                    if (status == Status.Ok)
                        status = Read(port, out state, out changes);
                    if (status == Status.Ok)
                        status = Acknowledge(port, changes & (Resetting | WarmReset));
                    if (status != Status.Ok || (state & (Connected | Enabled | Resetting)) == (Connected | Enabled))
                        break;
                    if (!IsThere(state) && (state & Resetting) == 0)
                        return Status.DeviceRemoved;
                    if (waited >= ResetMilliseconds)
                        return Status.TimedOut;
                }

                if (status == Status.Ok)
                    status = _link.Pause(RecoveryMilliseconds);
            }

            if (status == Status.Ok)
                speed = _isSuper ? UsbSpeed.Super : (state & LowSpeed) != 0 ? UsbSpeed.Low : (state & HighSpeed) != 0 ? UsbSpeed.High : UsbSpeed.Full;
            return status;
        }

        private Status Read(Port port, out uint state, out uint changes)
        {
            var status = _link.Read(FromPort, GetStatus, 0, port.Number, 4, out var said);
            var isWhole = said.Length == 4;
            state = isWhole ? (uint)(said[0] | said[1] << 8) : 0;
            changes = isWhole ? (uint)(said[2] | said[3] << 8) & (_isSuper ? AllSuperChanges : AllChanges) : 0;
            return status == Status.Ok && !isWhole ? Status.DeviceError : status;
        }

        // A USB 3 link that did not come up says that nothing is connected, and only a reset helps it (USB 3.2 §10.16.2.6).
        private bool IsThere(uint state) => (state & Connected) != 0 || (_isSuper && (state >> LinkShift & 0xF) is LinkInactive or LinkCompliance);

        // Until all are, the hub goes on to say that the port has changed.
        private Status Acknowledge(Port port, uint changes)
        {
            var status = Status.Ok;
            for (var bit = 0; bit < 8 && status == Status.Ok; bit++)
            {
                if ((changes & 1 << bit) != 0)
                    status = _link.Send(ToPort, ClearFeature, FeatureOf(bit), port.Number);
            }

            return status;
        }

        // Its own power came or went, or all its ports together take too much: there is nothing to do but to say so.
        private void AcknowledgeHub()
        {
            if (_link.Read(FromHub, GetStatus, 0, 0, 4, out var said) != Status.Ok || said.Length != 4)
                return;
            if ((said[2] & 2) != 0 && (said[0] & 2) != 0)
                _log("what is on the hub takes too much power");
            for (var bit = 0u; bit < 2; bit++)
            {
                if ((said[2] & 1 << (int)bit) != 0)
                    _link.Send(ToHub, ClearFeature, bit, 0);
            }
        }

        // USB 2.0 table 11-17, USB 3.2 table 10-9: from 16 on in order, but for three of USB 3.
        private uint FeatureOf(int change) => (_isSuper ? change : 0) switch
        {
            5 => 29,
            6 => 25,
            7 => 26,
            _ => 16 + (uint)change,
        };

        private sealed class Port
        {
            public Port(uint number) => Number = number;

            public uint Number { get; }

            public bool IsChanged { get; set; } = true;

            /// <summary>The bus has what is on it.</summary>
            public bool IsAttached { get; set; }

            /// <summary>The bus had a device on it when the machine fell asleep, and still keeps it.</summary>
            public bool WasAttached { get; set; }

            /// <summary>How often in a row the hub did not answer about it.</summary>
            public int Failures { get; set; }

            /// <summary>How often in a row what is on it could not be brought up.</summary>
            public int Refusals { get; set; }
        }
    }
}
