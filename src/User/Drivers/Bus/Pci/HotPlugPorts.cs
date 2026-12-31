#nullable enable
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Pci
{
    /// <summary>
    /// The hot-plug ports that the system deals with itself (#72): one thread looks at each <see cref="PciePort"/> when it interrupts, or
    /// once a second when it cannot, and passes what it asks for on to Device, which calls the driver back in order with everything else.
    /// </summary>
    internal sealed class HotPlugPorts
    {
        private const ulong LookNanoseconds = 1_000_000_000;
        private const ulong LinkNanoseconds = 1_000_000_000;
        private const int MaxPorts = 63;
        private const ulong WakeBit = 1UL << 63;

        private readonly List<Entry> _entries = new List<Entry>();
        private Lock _lock;
        private Notification _events;
        private bool _isRunning;
        private bool _isStopping;
        private bool _isSuspended;

        /// <summary>Takes over the port that <paramref name="device"/> is, whose slot is <paramref name="hostBridge"/>'s.</summary>
        public Status Add(DeviceContext device, DeviceContext hostBridge, PciFunction function)
        {
            var status = device.Configuration(out var config);
            if (status != Status.Ok)
                return status;
            _lock.Enter();
            status = Begin();
            var bit = Free();
            if (status == Status.Ok && bit < 0)
                status = Status.QuotaExceeded;
            if (status == Status.Ok)
            {
                var name = function.Bus + ":" + function.Device + "." + function.Function;
                var irq = OpenInterrupt(device, config, 1UL << bit);
                var port = PciePort.Open(config.Space, function.HotPlugAt, Clock.MonotonicNanoseconds, text => Debug.Print("port " + name + ": " + text), irq != null);
                config.Enable(PciCommand.MemorySpace | PciCommand.BusMaster);
                _entries.Add(new Entry(device, hostBridge, function, config, bit, port, irq));
                Debug.Print("port " + name + (port.IsOn ? " has a card" : " is empty") + (irq == null ? ", polled" : ", with interrupts"));
                _events.Signal(WakeBit);
            }

            _lock.Exit();
            // A card can have come or gone since the buses were read.
            if (status == Status.Ok)
                hostBridge.SlotEvent(function.SecondaryBus, 0, eject: false);
            return status;
        }

        /// <summary>
        /// The configuration space of the port with <paramref name="requesterId"/>, null when it is none of these: it is mapped here, and
        /// the kernel maps nothing twice.
        /// </summary>
        public RegisterBlock? SpaceOf(DeviceContext hostBridge, uint requesterId)
        {
            RegisterBlock? space = null;
            _lock.Enter();
            foreach (var entry in _entries)
                space = entry.HostBridge == hostBridge && entry.RequesterId == requesterId ? entry.Space : space;
            _lock.Exit();
            return space;
        }

        public bool Owns(RegisterBlock space)
        {
            var isOurs = false;
            _lock.Enter();
            foreach (var entry in _entries)
                isOurs |= entry.Space == space;
            _lock.Exit();
            return isOurs;
        }

        /// <summary>
        /// Whether what was in the slot on <paramref name="bus"/> has gone since the last time this was asked, also when there is something
        /// in it again. The port knows; the card's own registers may be mapped by its driver, and then nobody else can look.
        /// </summary>
        public bool HasGone(DeviceContext hostBridge, uint bus)
        {
            var hasGone = false;
            _lock.Enter();
            foreach (var entry in _entries)
            {
                if (entry.HostBridge != hostBridge || entry.Bus != bus)
                    continue;
                hasGone = entry.HasGone;
                entry.HasGone = false;
            }

            _lock.Exit();
            return hasGone;
        }

        public void Remove(DeviceContext device, bool surprise)
        {
            _lock.Enter();
            for (var i = _entries.Count - 1; i >= 0; i--)
            {
                if (_entries[i].Device != device)
                    continue;
                _entries[i].Close(surprise);
                _entries.RemoveAt(i);
            }

            _lock.Exit();
        }

        /// <summary>The ejection of what is behind the port to <paramref name="bus"/> has ended, whoever asked for it.</summary>
        public void EjectEnded(DeviceContext hostBridge, uint bus, bool isEmpty)
        {
            _lock.Enter();
            foreach (var entry in _entries)
            {
                if (entry.HostBridge != hostBridge || entry.Bus != bus)
                    continue;
                if (isEmpty)
                    entry.Port.Ejected(Clock.MonotonicNanoseconds);
                else
                    entry.Port.NotEjected(Clock.MonotonicNanoseconds);
                _events.Signal(WakeBit);
            }

            _lock.Exit();
        }

        public void Suspend()
        {
            _lock.Enter();
            _isSuspended = true;
            _lock.Exit();
        }

        /// <summary>Of the ports that can be reached.</summary>
        public void RestoreConfiguration()
        {
            foreach (var entry in _entries)
                entry.Config.Restore();
        }

        /// <summary>After the machine slept (#109), once the ports have their configuration back: waits until the cards can be used again.</summary>
        public void Resume()
        {
            _lock.Enter();
            foreach (var entry in _entries)
                entry.Port.Resume(Clock.MonotonicNanoseconds, !entry.IsPolled);
            var until = Clock.MonotonicNanoseconds + LinkNanoseconds;
            while (!HaveSettled() && Clock.MonotonicNanoseconds < until)
                Thread.Sleep(10);
            foreach (var entry in _entries)
                entry.Port.Settle();
            _isSuspended = false;
            _lock.Exit();
            if (_isRunning)
                _events.Signal(WakeBit);
            // Another card can be in the slot now, which the port does not know.
            foreach (var entry in _entries)
                entry.HostBridge.SlotEvent(entry.Bus, 0, eject: false);
        }

        private bool HaveSettled()
        {
            foreach (var entry in _entries)
            {
                if (!entry.Port.HasSettled)
                    return false;
            }

            return true;
        }

        public void Stop()
        {
            _lock.Enter();
            foreach (var entry in _entries)
                entry.Close(surprise: false);
            _entries.Clear();
            _isStopping = true;
            if (_isRunning)
                _events.Signal(WakeBit);
            _lock.Exit();
        }

        // Under the lock.
        private Status Begin()
        {
            if (_isRunning)
                return Status.Ok;
            _events = Notification.Create(out var status);
            if (status != Status.Ok)
                return status;
            _isRunning = Thread.Start(Run) != null;
            if (_isRunning)
                return Status.Ok;
            _events.Close();
            return Status.QuotaExceeded;
        }

        private int Free()
        {
            ulong used = 0;
            foreach (var entry in _entries)
                used |= 1UL << entry.Bit;
            for (var bit = 0; bit < MaxPorts; bit++)
            {
                if ((used >> bit & 1) == 0)
                    return bit;
            }

            return -1;
        }

        // Null where the platform or the port has none. The message goes through entry 0, which every message number then reads.
        private Irq? OpenInterrupt(DeviceContext device, PciConfig config, ulong bits)
        {
            config.Enable(PciCommand.InterruptDisable);
            if (device.MessageInterrupt(_events, bits, out var irq) != Status.Ok)
                return null;
            if (config.TryFindMsiXTable(out var bar, out var offset, out var entries))
            {
                config.Enable(PciCommand.MemorySpace);
                var isSet = device.MapBar(config, bar, out var table) == Status.Ok && offset + (ulong)entries * 16 <= table.Length;
                for (var i = 0; isSet && i < entries; i++)
                    isSet = config.EnableMsiX(table, i, irq.MsiAddress, irq.MsiData) == Status.Ok;
                if (isSet)
                    return irq;
            }

            if (config.EnableMsi(irq.MsiAddress, irq.MsiData) == Status.Ok)
                return irq;
            irq.Close();
            return null;
        }

        private void Run()
        {
            var requests = new List<Request>();
            while (true)
            {
                _lock.Enter();
                if (_isStopping)
                {
                    _lock.Exit();
                    return;
                }

                ulong least = 0;
                foreach (var entry in _entries)
                {
                    if (_isSuspended)
                        break;
                    var request = entry.Port.Step(Clock.MonotonicNanoseconds, out var wait);
                    if (entry.IsPolled && (wait == 0 || wait > LookNanoseconds))
                        wait = LookNanoseconds;
                    if (wait != 0 && (least == 0 || wait < least))
                        least = wait;
                    entry.HasGone |= request == PortRequest.Check && !entry.Port.IsOn;
                    if (request != PortRequest.None)
                        requests.Add(new Request(entry.HostBridge, entry.Bus, request == PortRequest.Eject));
                }

                _lock.Exit();
                // Not under the lock: Device may be calling this driver, which waits for it.
                foreach (var request in requests)
                    request.HostBridge.SlotEvent(request.Bus, 0, request.IsEjection);
                requests.Clear();
                _events.Wait(least, out _);
            }
        }

        private readonly struct Request
        {
            public Request(DeviceContext hostBridge, uint bus, bool isEjection)
            {
                HostBridge = hostBridge;
                Bus = bus;
                IsEjection = isEjection;
            }

            public DeviceContext HostBridge { get; }

            public uint Bus { get; }

            public bool IsEjection { get; }
        }

        private sealed class Entry
        {
            private readonly Irq? _irq;

            public Entry(DeviceContext device, DeviceContext hostBridge, PciFunction function, PciConfig config, int bit, PciePort port, Irq? irq)
            {
                Device = device;
                HostBridge = hostBridge;
                Bus = function.SecondaryBus;
                RequesterId = function.RequesterId;
                Config = config;
                Bit = bit;
                Port = port;
                _irq = irq;
            }

            public DeviceContext Device { get; }

            public DeviceContext HostBridge { get; }

            /// <summary>The bus behind it, whose device 0 is the slot.</summary>
            public uint Bus { get; }

            public uint RequesterId { get; }

            public PciConfig Config { get; }

            public RegisterBlock Space => Config.Space;

            public int Bit { get; }

            /// <summary>Its card went, and nobody has asked yet.</summary>
            public bool HasGone { get; set; }

            public PciePort Port { get; }

            public bool IsPolled => _irq == null;

            public void Close(bool surprise)
            {
                if (!surprise)
                    Port.Close();
                _irq?.Close();
            }
        }
    }
}
