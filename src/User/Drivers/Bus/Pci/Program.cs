using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Pci
{
    /// <summary>
    /// The PCI bus driver (#52). Device gives it a host bridge: its ECAM window (Mmio 0, described with its physical base)
    /// and its bus range. It enumerates the window (<see cref="PciEnumerator"/>), gives the window back so each function's
    /// configuration page can be carved on its own, then reports each type 0 function with its keys (vendor and device,
    /// then its class at three lengths), its configuration page, its memory BARs (and on x86 its I/O BARs), and a grant
    /// for its requester id of <see cref="DmaPages"/> DMA pages and <see cref="Msis"/> MSIs. A function that cannot send MSIs
    /// gets its wired line (#65), where the firmware routes it: ACPI's _PRT, not yet the device tree's interrupt-map.
    /// The firmware says when a slot is to be looked at or emptied (#66, <see cref="PciSlots"/>).
    /// </summary>
    [Driver("pci", Version = "0.1.0", Kind = DriverKind.Bus)]
    [MatchBus("pci-host")]
    [BootStart]
    [Requires(DriverResources.Mmio)]
    internal sealed class PciBus : IDriver, ISlotDriver
    {
        private const ulong DmaPages = 256;
        private const ulong Msis = 8;
        private const uint LastSlot = 31;

        private readonly System.Collections.Generic.List<HostBridge> _bridges = new System.Collections.Generic.List<HostBridge>();

        private static int Main() => DriverHost.Run(new PciBus());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            if (!device.TryDescribe(ResourceKind.Mmio, 0, out var ecam, out var bytes) || !device.TryDescribe(ResourceKind.BusRange, 0, out var first, out var last))
                return Status.NotFound;
            var status = device.MapRegisters(0, out var window);
            if (status != Status.Ok)
                return status;
            var functions = PciEnumerator.Enumerate(window, (uint)first, (uint)last);
            ((MmioRegisterBlock)window).Close();
            device.Release(ResourceKind.Mmio, 0);
            Debug.Print("found " + functions.Count + " functions on buses " + first + "-" + last);

            var bridge = new HostBridge(device, ecam, (uint)first, (uint)last, functions);
            _bridges.Add(bridge);
            foreach (var function in functions)
            {
                if (function.IsBridge)
                    continue;
                // A card that was plugged in while nobody looked.
                if (function.Unassigned.Count != 0)
                    Place(bridge, function);
                Report(bridge, function);
            }

            return Status.Ok;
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
            _bridges.Remove(Find(device));
            return Status.Ok;
        }

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;

        private sealed class HostBridge
        {
            public HostBridge(DeviceContext device, ulong ecam, uint firstBus, uint lastBus, System.Collections.Generic.List<PciFunction> functions)
            {
                Device = device;
                Ecam = ecam;
                FirstBus = firstBus;
                LastBus = lastBus;
                Slots = new PciSlots(functions, Open, page => ((MmioRegisterBlock)page).Close(), Debug.Print);
            }

            public DeviceContext Device { get; }

            public ulong Ecam { get; }

            public uint FirstBus { get; }

            public uint LastBus { get; }

            public PciSlots Slots { get; }

            private RegisterBlock Open(uint requesterId) => Device.OpenConfiguration(requesterId, out var page) == Status.Ok ? page : null;
        }
    }
}
