using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.Drivers
{
    /// <summary>
    /// A child device a bus driver is reporting (#52): each call describes one resource, which Device checks and carves;
    /// <see cref="Commit"/> hands the child to its driver. A refused resource gives its reason and the rest go on.
    /// </summary>
    public sealed class ChildBuilder
    {
        private readonly DeviceManagerProxy _manager;
        private byte _mmio;
        private byte _ports;
        private byte _lines;
        private byte _slots;

        internal ChildBuilder(ulong id, DeviceManagerProxy manager)
        {
            Id = id;
            _manager = manager;
        }

        public ulong Id { get; }

        /// <summary>Registers at <paramref name="physicalBase"/>, <paramref name="bytes"/> long: the next MMIO resource.</summary>
        public Status Mmio(ulong physicalBase, ulong bytes) => _manager.DescribeResource(Id, ResourceKind.Mmio, physicalBase, bytes, 0, _mmio++);

        public Status Ports(ulong first, ulong count) => _manager.DescribeResource(Id, ResourceKind.IoPorts, first, count, 0, _ports++);

        public Status Irq(uint line, bool level, bool activeLow) =>
            _manager.DescribeResource(Id, ResourceKind.Irq, line, level ? 1UL : 0, activeLow ? 1UL : 0, _lines++);

        /// <summary>
        /// The line where the interrupt pin <paramref name="pin"/> (0 for INTA) of a PCI device arrives (#65), shared with the other
        /// devices on it: the next interrupt. <see cref="Status.NotFound"/> when the firmware did not say.
        /// </summary>
        public Status PciInterrupt(uint bus, uint device, uint pin) =>
            _manager.DescribeResource(Id, ResourceKind.PciInterrupt, bus << 8 | device << 3 | pin, 0, 0, _lines);

        /// <summary>A PCI function's 4 KiB configuration page.</summary>
        public Status PciConfig(ulong physicalBase) => _manager.DescribeResource(Id, ResourceKind.PciConfig, physicalBase, 4096, 0, 0);

        /// <summary>The device's DMA memory and MSIs: its PCI requester id, and how many pages and MSIs it may hold.</summary>
        public Status Grant(uint requesterId, ulong dmaPages, ulong msis) =>
            _manager.DescribeResource(Id, ResourceKind.Grant, requesterId, dmaPages, msis, 0);

        /// <summary>A PCI host bridge's buses, which Device checks its children against.</summary>
        public Status BusRange(uint first, uint last) => _manager.DescribeResource(Id, ResourceKind.BusRange, first, last, 0, 0);

        /// <summary>A PCI host bridge whose hot-plug slots the system deals with, and not the firmware (#72).</summary>
        public Status NativeHotPlug() => _manager.DescribeResource(Id, ResourceKind.NativeHotPlug, 0, 0, 0, 0);

        /// <summary>
        /// A slot or port that the child sits in (#72), from the innermost; <paramref name="canEject"/> when this driver empties it for a user
        /// (<see cref="ISlotDriver"/>).
        /// </summary>
        public Status Slot(uint bus, uint slot, bool canEject) => _manager.DescribeResource(Id, ResourceKind.Slot, bus << 8 | slot, canEject ? 1UL : 0, 0, _slots++);

        /// <summary>The address that the firmware has for a network card (#134), for the child itself or, with <paramref name="place"/>, for a device behind it.</summary>
        public Status NetworkAddress(ulong address, ulong place, int index) =>
            _manager.DescribeResource(Id, ResourceKind.NetworkAddress, address, place, 0, (byte)index);

        /// <summary>
        /// An interface of a USB device (#82), which the bus driver serves on <paramref name="endpoint"/> as an <see cref="IUsbInterface"/>, and knows
        /// by <paramref name="badge"/>. Device takes it back from each driver that it gives it to.
        /// </summary>
        public Status UsbInterface(Endpoint endpoint, ulong badge)
        {
            // A copy: this one closes here.
            var lent = endpoint.ForLending(badge, out var status);
            if (status != Status.Ok)
                return status;
            status = _manager.AddResource(Id, new Capability(lent.Handle), ResourceKind.UsbInterface, 0);
            lent.Close();
            return status;
        }

        public Status Commit() => _manager.CommitChild(Id);
    }
}
