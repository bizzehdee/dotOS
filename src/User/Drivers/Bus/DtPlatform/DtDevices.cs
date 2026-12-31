#nullable enable

using System.Collections.Generic;
using DotOS.Drivers.Usb;

namespace DotOS.Drivers.DtPlatform
{
    /// <summary>A device-tree device to report (#52): its match keys and what Device should carve for it.</summary>
    internal sealed class DtDevice
    {
        public string Path { get; set; } = string.Empty;

        public List<string> Keys { get; } = new List<string>();

        public List<ulong> RegisterBases { get; } = new List<ulong>();

        public List<ulong> RegisterSizes { get; } = new List<ulong>();

        public List<uint> Lines { get; } = new List<uint>();

        public List<bool> Levels { get; } = new List<bool>();

        public List<bool> ActiveLows { get; } = new List<bool>();

        /// <summary>Its bus says how a device there reaches memory (<c>dma-ranges</c>).</summary>
        public bool ReachesMemory { get; set; }

        /// <summary>The addresses that the firmware has for network cards behind it, and which device each is for (<see cref="UsbPlace"/>).</summary>
        public List<ulong> NetworkAddresses { get; } = new List<ulong>();

        public List<ulong> NetworkPlaces { get; } = new List<ulong>();

        public bool IsPciHost { get; set; }

        public uint FirstBus { get; set; }

        public uint LastBus { get; set; }
    }

    /// <summary>
    /// What a device tree's platform reports (#52): every enabled node with a <c>compatible</c> under the root or a
    /// <c>simple-bus</c>, except interrupt controllers that are nothing else (a GPIO controller is), with <c>dt:&lt;compatible&gt;</c> keys, its <c>reg</c> ranges
    /// (translated through a <c>simple-bus</c>'s <c>ranges</c>) and its interrupts, decoded by its controller: the GIC's three
    /// cells (SPI n is line 32 + n, PPI n is 16 + n), the PLIC's one, the APLIC's two, and the BCM2835's bank and bit (#131). A <c>pci-host-ecam-generic</c>
    /// node is a <c>bus:pci-host</c> with its ECAM window and <c>bus-range</c>. Pure: tested on the host.
    /// </summary>
    internal static class DtDevices
    {
        private const ulong BusBytes = 1UL << 20;
        private const int AddressBytes = 6;
        private const int MostNetworkCards = 4;
        private const uint BroadcomBanks = 3;
        private const uint BroadcomBankBits = 32;

        /// <summary>The devices to report; <paramref name="disabled"/>, when given, collects the paths of those the firmware disabled.</summary>
        public static List<DtDevice> Find(FdtReader tree, List<string>? disabled = null)
        {
            var devices = new List<DtDevice>();
            foreach (var node in tree.Nodes)
            {
                var parent = node.Parent;
                if (parent == null || !(parent.Parent == null || parent.IsCompatible("simple-bus")))
                    continue;
                var compatible = node.Strings("compatible");
                if (compatible.Length == 0 || node.Has("interrupt-controller") && !node.Has("gpio-controller") || node.IsCompatible("simple-bus"))
                    continue;
                if (!IsEnabled(node))
                {
                    disabled?.Add(Path(node) + " (dt:" + compatible[0] + ")");
                    continue;
                }

                var device = new DtDevice { Path = Path(node), ReachesMemory = parent.Has("dma-ranges") };
                foreach (var value in compatible)
                    device.Keys.Add("dt:" + value);
                Registers(node, device);
                NetworkCards(tree, node, device);
                if (node.IsCompatible("pci-host-ecam-generic"))
                {
                    device.IsPciHost = true;
                    device.Keys.Insert(0, "bus:pci-host");
                    var range = node.Cells("bus-range");
                    device.FirstBus = range.Length >= 2 ? range[0] : 0;
                    device.LastBus = range.Length >= 2 ? range[1]
                        : device.RegisterSizes.Count > 0 && device.RegisterSizes[0] >= BusBytes ? (uint)(device.RegisterSizes[0] / BusBytes - 1) : 0;
                }
                else
                {
                    Interrupts(tree, node, device);
                }

                devices.Add(device);
            }

            return devices;
        }

        private static bool IsEnabled(FdtNode node)
        {
            var status = node.Strings("status");
            return status.Length == 0 || status[0] == "okay" || status[0] == "ok";
        }

        // reg in the parent's cells, each address carried up through any ranges between it and the root.
        private static void Registers(FdtNode node, DtDevice device)
        {
            var parent = node.Parent!;
            var addressCells = CellsOf(parent, "#address-cells", 2);
            var sizeCells = CellsOf(parent, "#size-cells", 1);
            var reg = node.Cells("reg");
            var stride = (int)(addressCells + sizeCells);
            for (var at = 0; stride > 0 && addressCells <= 2 && sizeCells <= 2 && at + stride <= reg.Length; at += stride)
            {
                var address = Number(reg, at, (int)addressCells);
                var size = Number(reg, at + (int)addressCells, (int)sizeCells);
                if (size == 0 || !Translate(parent, ref address))
                    continue;
                device.RegisterBases.Add(address);
                device.RegisterSizes.Add(size);
            }
        }

        // USB network chips on the board: under their controller, with a node for each hub on the way, and the port as reg.
        private static void NetworkCards(FdtReader tree, FdtNode controller, DtDevice device)
        {
            foreach (var node in tree.Nodes)
            {
                var said = node.Property("local-mac-address");
                if (said == null || said.Length != AddressBytes || device.NetworkAddresses.Count == MostNetworkCards)
                    continue;
                var ports = string.Empty;
                FdtNode? at = node;
                for (; at != null && at != controller; at = at.Parent)
                {
                    var reg = at.Cells("reg");
                    ports = (reg.Length == 1 ? reg[0].ToString() : "0") + (ports.Length == 0 ? string.Empty : "." + ports);
                }

                if (at == null || at == node)
                    continue;
                ulong address = 0;
                for (var i = 0; i < AddressBytes; i++)
                    address |= (ulong)said[i] << (i * 8);
                foreach (var name in node.Strings("compatible"))
                {
                    var comma = name.IndexOf(',');
                    var place = name.StartsWith("usb", System.StringComparison.Ordinal) && comma > 0 ? UsbPlace.Of(ports, name.Substring(3, comma - 3), name.Substring(comma + 1)) : 0;
                    // An address of nobody, or of several, is one that the firmware did not fill in.
                    if (place == 0 || address == 0 || (address & 1) != 0)
                        continue;
                    device.NetworkAddresses.Add(address);
                    device.NetworkPlaces.Add(place);
                    break;
                }
            }
        }

        // Up through each simple-bus's ranges (child address, parent address, size); an empty ranges is the identity.
        private static bool Translate(FdtNode bus, ref ulong address)
        {
            for (var node = bus; node.Parent != null; node = node.Parent)
            {
                var ranges = node.Property("ranges");
                if (ranges == null)
                    return false;
                if (ranges.Length == 0)
                    continue;
                var childCells = (int)CellsOf(node, "#address-cells", 2);
                var parentCells = (int)CellsOf(node.Parent, "#address-cells", 2);
                var sizeCells = (int)CellsOf(node, "#size-cells", 1);
                var cells = node.Cells("ranges");
                var stride = childCells + parentCells + sizeCells;
                var mapped = false;
                for (var at = 0; stride > 0 && childCells <= 2 && parentCells <= 2 && sizeCells <= 2 && at + stride <= cells.Length; at += stride)
                {
                    var child = Number(cells, at, childCells);
                    var parentAddress = Number(cells, at + childCells, parentCells);
                    var size = Number(cells, at + childCells + parentCells, sizeCells);
                    if (address >= child && address - child < size)
                    {
                        address = parentAddress + (address - child);
                        mapped = true;
                        break;
                    }
                }

                if (!mapped)
                    return false;
            }

            return true;
        }

        private static void Interrupts(FdtReader tree, FdtNode node, DtDevice device)
        {
            var cells = node.Cells("interrupts");
            var controller = InterruptParent(tree, node);
            if (cells.Length == 0 || controller == null)
                return;
            var width = (int)CellsOf(controller, "#interrupt-cells", 1);
            for (var at = 0; width > 0 && at + width <= cells.Length; at += width)
            {
                if (IsGic(controller) && width >= 3)
                {
                    var line = cells[at] == 0 ? 32 + cells[at + 1] : cells[at] == 1 ? 16 + cells[at + 1] : 0;
                    if (line != 0)
                        Add(device, line, cells[at + 2]);
                }
                else if (controller.IsCompatible("riscv,aplic") && width >= 2)
                {
                    Add(device, cells[at], cells[at + 1]);
                }
                else if (controller.IsCompatible("riscv,plic0") || controller.IsCompatible("sifive,plic-1.0.0"))
                {
                    Add(device, cells[at], 4);
                }
                else if (controller.IsCompatible("brcm,bcm2836-armctrl-ic") && width >= 2)
                {
                    // Always levels, whatever a flag would say; the kernel's numbers for them (BroadcomIrq).
                    if (cells[at] < BroadcomBanks && cells[at + 1] < BroadcomBankBits)
                        Add(device, cells[at] * BroadcomBankBits + cells[at + 1], 4);
                }
            }
        }

        // Flags as the GIC and APLIC bindings give them: 1 rising edge, 2 falling edge, 4 high level, 8 low level.
        private static void Add(DtDevice device, uint line, uint flags)
        {
            device.Lines.Add(line);
            device.Levels.Add((flags & 0xC) != 0);
            device.ActiveLows.Add((flags & 0xA) != 0);
        }

        private static bool IsGic(FdtNode node) =>
            node.IsCompatible("arm,gic-v3") || node.IsCompatible("arm,cortex-a15-gic") || node.IsCompatible("arm,gic-400") || node.IsCompatible("arm,cortex-a7-gic");

        private static FdtNode? InterruptParent(FdtReader tree, FdtNode node)
        {
            for (FdtNode? at = node; at != null; at = at.Parent)
            {
                if (at.TryCell("interrupt-parent", out var phandle))
                    return tree.ByPhandle(phandle);
            }

            return null;
        }

        private static uint CellsOf(FdtNode node, string name, uint fallback) => node.TryCell(name, out var value) ? value : fallback;

        private static ulong Number(uint[] cells, int at, int count) => count == 2 ? (ulong)cells[at] << 32 | cells[at + 1] : count == 1 ? cells[at] : 0;

        private static string Path(FdtNode node) => node.Parent == null ? "/" : node.Parent.Parent == null ? "/" + node.Name : Path(node.Parent) + "/" + node.Name;
    }
}
