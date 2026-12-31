using System.Collections.Generic;
using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Drivers.DtPlatform
{
    /// <summary>
    /// The device-tree platform driver (#52, plan D11). Device gives it the platform node with the kernel's copy of the
    /// device tree; it reports each device <see cref="DtDevices"/> finds, with its registers and interrupts, and each PCI
    /// host bridge with its ECAM window and bus range. A resource Device refuses (the kernel's own console or interrupt
    /// controller) is logged and the device reported without it.
    /// </summary>
    [Driver("dt-platform", Version = "0.1.0", Kind = DriverKind.Bus)]
    [MatchBus("platform-dt")]
    [BootStart]
    internal sealed class DtPlatform : IDriver, IResumableDriver
    {
        /// <summary>These devices have no requester id. PCI's have 16 bits, so with these no IOMMU takes one of them for a PCI function.</summary>
        private const uint FirstRequester = 0x8000_0000;

        private const ulong DmaPages = 256;

        private static int Main() => DriverHost.Run(new DtPlatform());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = device.Firmware(out var blob);
            var tree = status == Status.Ok ? FdtReader.Open(blob) : null;
            if (tree == null)
            {
                Debug.Print("no device tree");
                return status == Status.Ok ? Status.InvalidArgument : status;
            }

            var disabled = new List<string>();
            var devices = DtDevices.Find(tree, disabled);
            foreach (var path in disabled)
                Debug.Print("skipped " + path + ", which the firmware disabled");
            for (var at = 0; at < devices.Count; at++)
            {
                var found = devices[at];
                if (device.ReportChild(string.Join("\n", found.Keys.ToArray()), out var child) != Status.Ok)
                {
                    Debug.Print("could not report " + found.Path);
                    continue;
                }

                var whole = true;
                for (var i = 0; i < found.RegisterBases.Count; i++)
                    whole &= child.Mmio(found.RegisterBases[i], found.RegisterSizes[i]) == Status.Ok;
                for (var i = 0; i < found.Lines.Count; i++)
                    whole &= child.Irq(found.Lines[i], found.Levels[i], found.ActiveLows[i]) == Status.Ok;
                // Only a driver that says in its manifest that it needs DMA is given this.
                if (found.ReachesMemory)
                    whole &= child.Grant(FirstRequester + (uint)at, DmaPages, 0) == Status.Ok;
                for (var i = 0; i < found.NetworkAddresses.Count; i++)
                    whole &= child.NetworkAddress(found.NetworkAddresses[i], found.NetworkPlaces[i], i) == Status.Ok;
                if (found.IsPciHost)
                {
                    // No firmware runs that could deal with its slots.
                    whole &= child.BusRange(found.FirstBus, found.LastBus) == Status.Ok;
                    whole &= child.NativeHotPlug() == Status.Ok;
                }

                child.Commit();
                Debug.Print("reported " + found.Path + " (" + found.Keys[0] + ")" + (whole ? string.Empty : ", without a resource Device refused"));
            }

            return Status.Ok;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise) => Status.Ok;

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;

        public Status Resume() => Status.Ok;
    }
}
