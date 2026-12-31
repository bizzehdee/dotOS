using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Pci
{
    /// <summary>
    /// The PCI bus driver (#52). Device gives it a host bridge: its ECAM window (Mmio 0, described with its physical base)
    /// and its bus range. It enumerates the window (<see cref="PciEnumerator"/>), gives the window back so each function's
    /// configuration page can be carved on its own, then reports each type 0 function with its keys (vendor and device,
    /// then its class at three lengths), its configuration page, its memory BARs (and on x86 its I/O BARs), and a grant
    /// for its requester id of <see cref="DmaPages"/> DMA pages and <see cref="Msis"/> MSIs. A function that cannot send MSIs
    /// gets its wired line (#65), where the firmware routes it: ACPI's _PRT, not yet the device tree's interrupt-map.
    /// The firmware says when a slot is to be looked at or emptied (#66, <see cref="PciSlots"/>), or, where the system owns the slots, the
    /// ports do (#72): each is reported as a device of its own, which comes back to this driver (<see cref="HotPlugPorts"/>).
    /// </summary>
    [Driver("pci", Version = "0.1.0", Kind = DriverKind.Bus)]
    [MatchBus("pci-host")]
    [MatchBus("pcie-port")]
    [BootStart]
    [Requires(DriverResources.Mmio | DriverResources.Irq)]
    internal sealed class PciBus : IDriver, ISlotDriver, IResumableDriver
    {
        private const ulong DmaPages = 256;
        private const ulong Msis = 8;
        private const uint LastSlot = 31;
        private const ulong SettleMilliseconds = 100;
        private const string PortKey = "bus:pcie-port";

        // Changed by Device's calls alone, which come one at a time.
        private readonly System.Collections.Generic.List<HostBridge> _bridges = new System.Collections.Generic.List<HostBridge>();
        private readonly HotPlugPorts _ports = new HotPlugPorts();
        private readonly System.Collections.Generic.List<PciConfig> _asleep = new System.Collections.Generic.List<PciConfig>();

        private static int Main() => DriverHost.Run(new PciBus());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            if (device.MatchKey == PortKey)
                return AddPort(device);
            if (!device.TryDescribe(ResourceKind.Mmio, 0, out var ecam, out var bytes) || !device.TryDescribe(ResourceKind.BusRange, 0, out var first, out var last))
                return Status.NotFound;
            var status = device.MapRegisters(0, out var window);
            if (status != Status.Ok)
                return status;
            var functions = PciEnumerator.Enumerate(window, (uint)first, (uint)last);
            ((MmioRegisterBlock)window).Close();
            device.Release(ResourceKind.Mmio, 0);
            Debug.Print("found " + functions.Count + " functions on buses " + first + "-" + last);

            var bridge = new HostBridge(device, ecam, (uint)first, (uint)last, functions, _ports);
            _bridges.Add(bridge);
            foreach (var function in functions)
            {
                if (function.IsBridge)
                {
                    if (bridge.IsNative && function.HotPlugAt != 0)
                        ReportPort(bridge, function);
                    continue;
                }

                // A card that was plugged in while nobody looked.
                if (function.Unassigned.Count != 0)
                    Place(bridge, function);
                Report(bridge, function);
            }

            return Status.Ok;
        }

        // It needs no DMA memory, and one interrupt.
        private static void ReportPort(HostBridge bridge, PciFunction port)
        {
            if (bridge.Device.ReportChild(PortKey, out var child) != Status.Ok)
                return;
            port.Child = child.Id;
            var whole = child.PciConfig(bridge.Ecam + port.Offset(bridge.FirstBus)) == Status.Ok;
            foreach (var bar in port.Bars)
                whole &= bar.IsIo || child.Mmio(bar.Address, bar.Size) == Status.Ok;
            whole &= child.Grant(port.RequesterId, 0, 1) == Status.Ok;
            child.Commit();
            Debug.Print("reported the hot-plug port at " + port.Bus + ":" + port.Device + "." + port.Function + (whole ? string.Empty : ", without a resource Device refused"));
        }

        private Status AddPort(DeviceContext device)
        {
            foreach (var bridge in _bridges)
            {
                foreach (var function in bridge.Slots.Functions)
                {
                    if (function.Child == device.Id)
                        return _ports.Add(device, bridge.Device, function);
                }
            }

            // Anyone who may report a child can use the key.
            return Status.NotFound;
        }

        // One that cannot be placed is reported without what it lacks, as its driver may do without.
        private static void Place(HostBridge bridge, PciFunction function)
        {
            if (bridge.Device.OpenConfiguration(function.RequesterId, out var page) != Status.Ok)
                return;
            bridge.Slots.TryPlace(page, 0, function);
            page.Close();
        }

        private static void Report(HostBridge bridge, PciFunction function)
        {
            if (bridge.Device.ReportChild(string.Join("\n", function.Keys()), out var child) != Status.Ok)
                return;
            function.Child = child.Id;
            var whole = child.PciConfig(bridge.Ecam + function.Offset(bridge.FirstBus)) == Status.Ok;
            foreach (var bar in function.Bars)
            {
                if (!bar.IsIo)
                    whole &= child.Mmio(bar.Address, bar.Size) == Status.Ok;
                else if (Platform.Architecture == "x64")
                    whole &= child.Ports(bar.Address, bar.Size) == Status.Ok;
            }

            // Every slot it sits in: its own, and that of each card with a bridge that it is behind.
            var at = function;
            for (var hops = 0; at != null && hops <= bridge.Slots.Functions.Count; hops++)
            {
                var above = bridge.Slots.BridgeOf(at.Bus);
                whole &= child.Slot(at.Bus, at.Device, bridge.IsNative && above != null && above.HotPlugAt != 0) == Status.Ok;
                at = above;
            }

            whole &= child.Grant(function.RequesterId, DmaPages, Msis) == Status.Ok;
            if (!function.HasMessages)
                whole &= Route(child, bridge.Slots.Functions, function);
            child.Commit();
            Debug.Print("reported " + function.Keys()[0] + " at " + function.Bus + ":" + function.Device + "." + function.Function
                + (whole ? string.Empty : ", without a resource Device refused"));
        }

        public Status CheckSlot(DeviceContext device, uint bus, uint slot)
        {
            var bridge = Find(device);
            if (bridge == null || bus < bridge.FirstBus || bus > bridge.LastBus || slot > LastSlot)
                return Status.InvalidArgument;
            if (slot == 0 && _ports.HasGone(device, bus))
            {
                Remove(device, bridge.Slots.Take(bus, slot), surprise: true);
                return Status.WouldBlock;       // and look again once they are gone
            }

            var isRead = bridge.Slots.TryCheck(bus, slot, out var gone, out var added);
            Remove(device, gone, surprise: true);
            foreach (var function in added)
                Report(bridge, function);
            return gone.Count != 0 ? Status.WouldBlock : isRead ? Status.Ok : Status.InvalidAddress;
        }

        public Status EjectSlot(DeviceContext device, uint bus, uint slot)
        {
            var bridge = Find(device);
            if (bridge == null || slot > LastSlot)
                return Status.InvalidArgument;
            return Remove(device, bridge.Slots.Take(bus, slot), surprise: false);
        }

        public Status EjectEnded(DeviceContext device, uint bus, uint slot, bool isEmpty)
        {
            _ports.EjectEnded(device, bus, isEmpty);
            return Status.Ok;
        }

        private static Status Remove(DeviceContext device, System.Collections.Generic.List<PciFunction> functions, bool surprise)
        {
            var result = Status.Ok;
            foreach (var function in functions)
            {
                if (function.Child == 0)
                    continue;
                Debug.Print("removes " + function.Keys()[0] + " at " + function.Bus + ":" + function.Device + "." + function.Function);
                var status = device.RemoveChild(function.Child, surprise);
                result = status == Status.Ok ? result : status;
            }

            return result;
        }

        private HostBridge Find(DeviceContext device)
        {
            foreach (var bridge in _bridges)
            {
                if (bridge.Device == device)
                    return bridge;
            }

            return null;
        }

        // True also when it has no pin, or the firmware no route for it.
        private static bool Route(ChildBuilder child, System.Collections.Generic.List<PciFunction> functions, PciFunction function)
        {
            foreach (var pin in PciEnumerator.Pins(functions, function))
            {
                var status = child.PciInterrupt(pin.Bus, pin.Device, pin.Pin);
                if (status != Status.NotFound)
                    return status == Status.Ok;
            }

            return true;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise)
        {
            if (device.MatchKey == PortKey)
                _ports.Remove(device, surprise);
            else
                _bridges.Remove(Find(device));
            return Status.Ok;
        }

        public Status Stop()
        {
            _ports.Stop();
            return Status.Ok;
        }

        /// <summary>
        /// Keeps the configuration of the bridges, and of what has no driver that does it, such as the display that the firmware set up (#109). A driver has
        /// its own function's mapped, so that it cannot be mapped here.
        /// </summary>
        public Status Suspend()
        {
            _ports.Suspend();
            foreach (var bridge in _bridges)
            {
                foreach (var function in bridge.Slots.Functions)
                {
                    if (_ports.SpaceOf(bridge.Device, function.RequesterId) != null || bridge.Device.OpenConfiguration(function.RequesterId, out var page) != Status.Ok)
                        continue;
                    var config = new PciConfig(page);
                    config.Save();
                    _asleep.Add(config);
                }
            }

            return Status.Ok;
        }

        // The functions are in the order of the buses, so each comes after the bridges it is behind.
        public Status Resume()
        {
            _ports.RestoreConfiguration();
            foreach (var config in _asleep)
                config.Restore();
            // Ports behind one of those bridges had none before.
            _ports.RestoreConfiguration();
            _ports.Resume();
            // What is behind a bridge had no power either, and is not to be asked anything sooner.
            Thread.Sleep(SettleMilliseconds);
            foreach (var config in _asleep)
            {
                config.Restore();
                ((MmioRegisterBlock)config.Space).Close();
            }

            _asleep.Clear();
            return Status.Ok;
        }

        private sealed class HostBridge
        {
            private readonly HotPlugPorts _ports;

            public HostBridge(DeviceContext device, ulong ecam, uint firstBus, uint lastBus, System.Collections.Generic.List<PciFunction> functions,
                HotPlugPorts ports)
            {
                _ports = ports;
                Device = device;
                Ecam = ecam;
                FirstBus = firstBus;
                LastBus = lastBus;
                IsNative = device.TryDescribe(ResourceKind.NativeHotPlug, 0, out _, out _);
                Slots = new PciSlots(functions, Open, Close, Debug.Print);
            }

            public DeviceContext Device { get; }

            public ulong Ecam { get; }

            public uint FirstBus { get; }

            public uint LastBus { get; }

            /// <summary>Whether the system deals with its hot-plug slots, and not the firmware (#72).</summary>
            public bool IsNative { get; }

            public PciSlots Slots { get; }

            private RegisterBlock Open(uint requesterId) =>
                _ports.SpaceOf(Device, requesterId) ?? (Device.OpenConfiguration(requesterId, out var page) == Status.Ok ? page : null);

            // A port's own stays mapped.
            private void Close(RegisterBlock page)
            {
                if (!_ports.Owns(page))
                    ((MmioRegisterBlock)page).Close();
            }
        }
    }
}
