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
    /// </summary>
    [Driver("pci", Version = "0.1.0", Kind = DriverKind.Bus)]
    [MatchBus("pci-host")]
    [BootStart]
    [Requires(DriverResources.Mmio)]
    internal sealed class PciBus : IDriver
    {
        private const ulong DmaPages = 256;
        private const ulong Msis = 8;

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

            var x86 = Platform.Architecture == "x64";
            foreach (var function in functions)
            {
                if (function.IsBridge)
                    continue;
                if (device.ReportChild(string.Join("\n", function.Keys()), out var child) != Status.Ok)
                    continue;
                var whole = child.PciConfig(ecam + function.Offset((uint)first)) == Status.Ok;
                foreach (var bar in function.Bars)
                {
                    if (!bar.IsIo)
                        whole &= child.Mmio(bar.Address, bar.Size) == Status.Ok;
                    else if (x86)
                        whole &= child.Ports(bar.Address, bar.Size) == Status.Ok;
                }

                whole &= child.Grant(function.RequesterId, DmaPages, Msis) == Status.Ok;
                if (!function.HasMessages)
                    whole &= Route(child, functions, function);
                child.Commit();
                Debug.Print("reported " + function.Keys()[0] + " at " + function.Bus + ":" + function.Device + "." + function.Function
                    + (whole ? string.Empty : ", without a resource Device refused"));
            }

            return Status.Ok;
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

        public Status RemoveDevice(DeviceContext device, bool surprise) => Status.Ok;

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;
    }
}
