using System;
using DotKernel.Abi;

namespace DotKernel.Drivers
{
    /// <summary>Which of a PCI function's decoders and abilities to turn on (its command register).</summary>
    [System.Flags]
    public enum PciCommand : ushort
    {
        None = 0,
        IoSpace = 1 << 0,
        MemorySpace = 1 << 1,
        BusMaster = 1 << 2,

        /// <summary>Stops the legacy wired interrupt, once MSIs are on.</summary>
        InterruptDisable = 1 << 10,
    }

    /// <summary>A decoded base address register.</summary>
    public readonly struct PciBar
    {
        public PciBar(int index, ulong address, bool isIo, bool is64Bit, bool isPrefetchable)
        {
            Index = index;
            Address = address;
            IsIo = isIo;
            Is64Bit = is64Bit;
            IsPrefetchable = isPrefetchable;
        }

        public int Index { get; }

        /// <summary>The bus address the firmware or bus driver assigned: physical memory, or the first I/O port.</summary>
        public ulong Address { get; }

        public bool IsIo { get; }

        /// <summary>A 64-bit memory BAR, which uses the next BAR's register too.</summary>
        public bool Is64Bit { get; }

        public bool IsPrefetchable { get; }
    }

    /// <summary>
    /// A PCI function's configuration space (#53; PCI Local Bus Specification 3.0, PCI Express Base Specification), over
    /// the <see cref="RegisterBlock"/> of its 4 KiB ECAM page: identity, the command register, BARs, the capability list,
    /// and programming MSI and MSI-X with an <see cref="Irq"/>'s address and data.
    /// </summary>
    public sealed class PciConfig
    {
        public const byte CapabilityMsi = 0x05;
        public const byte CapabilityMsiX = 0x11;

        private const ulong VendorRegister = 0x00;
        private const ulong DeviceRegister = 0x02;
        private const ulong CommandRegister = 0x04;
        private const ulong StatusRegister = 0x06;
        private const ulong ClassRegister = 0x08;
        private const ulong HeaderTypeRegister = 0x0E;
        private const ulong FirstBar = 0x10;
        private const ulong CapabilitiesPointer = 0x34;
        private const ushort StatusCapabilityList = 1 << 4;
        private const ushort NoVendor = 0xFFFF;
        private const int Type0Bars = 6;
        private const int Type1Bars = 2;
        internal const int MaxCapabilities = 48;          // 192 bytes of capabilities at 4 bytes each at least
        private const ushort MsiEnable = 1 << 0;
        private const ushort Msi64Bit = 1 << 7;
        private const ushort MsiMultipleEnable = 7 << 4;
        private const ushort MsiXEnable = 1 << 15;
        private const ushort MsiXFunctionMask = 1 << 14;
        private const ulong MsiXEntryBytes = 16;
        private const uint MsiXVectorMasked = 1;

        public PciConfig(RegisterBlock space) => Space = space;

        public RegisterBlock Space { get; }

        public ushort VendorId => Space.Read16(VendorRegister);

        public ushort DeviceId => Space.Read16(DeviceRegister);

        /// <summary>Class, subclass and programming interface, as 0xCCSSPP.</summary>
        public uint ClassCode => Space.Read32(ClassRegister) >> 8;

        /// <summary>Whether the function is gone: its capability revoked, or its vendor id reading all ones (§8.2).</summary>
        public bool IsGone => Space.IsGone || VendorId == NoVendor;

        public PciCommand Command => (PciCommand)Space.Read16(CommandRegister);

        /// <summary>Turns on <paramref name="flags"/>, leaving the rest of the command register as it was.</summary>
        public void Enable(PciCommand flags) => Space.Write16(CommandRegister, (ushort)(Space.Read16(CommandRegister) | (ushort)flags));

        public void Disable(PciCommand flags) => Space.Write16(CommandRegister, (ushort)(Space.Read16(CommandRegister) & ~(ushort)flags));

        /// <summary>
        /// BAR <paramref name="index"/> (0 to 5, or 0 and 1 of a bridge), decoded; false for an unimplemented BAR, the upper half of a
        /// 64-bit one, or an index out of range.
        /// </summary>
        public bool TryGetBar(int index, out PciBar bar)
        {
            bar = default;
            var header = Space.Read8(HeaderTypeRegister) & 0x7F;
            var bars = header == 0 ? Type0Bars : header == 1 ? Type1Bars : 0;
            if (index < 0 || index >= bars || IsUpperHalf(index))
                return false;
            var low = Space.Read32(FirstBar + 4 * (ulong)index);
            if (low == 0)
                return false;
            if ((low & 1) != 0)
            {
                bar = new PciBar(index, low & ~3UL, true, false, false);
                return true;
            }

            var is64 = ((low >> 1) & 3) == 2;
            if (is64 && index == bars - 1)
                return false;
            var address = (ulong)(low & ~0xFu);
            if (is64)
                address |= (ulong)Space.Read32(FirstBar + 4 * (ulong)(index + 1)) << 32;
            bar = new PciBar(index, address, false, is64, (low & 8) != 0);
            return true;
        }

        /// <summary>
        /// Whether this is still the function that had memory at each of <paramref name="addresses"/> (#159): nothing answers for one that was
        /// pulled out, and another card, or the same one plugged in anew, has none of its addresses.
        /// </summary>
        public bool IsStillAt(ReadOnlySpan<ulong> addresses)
        {
            if ((Space.Read32(0) & 0xFFFF) == NoVendor)
                return false;
            foreach (var address in addresses)
            {
                var isFound = false;
                for (var i = 0; i < Type0Bars && !isFound; i++)
                    isFound = TryGetBar(i, out var bar) && !bar.IsIo && bar.Address == address;
                if (!isFound)
                    return false;
            }

            return true;
        }

        /// <summary>The offset of the first capability with <paramref name="id"/> in the list, or 0.</summary>
        public ulong FindCapability(byte id) =>
            (Space.Read16(StatusRegister) & StatusCapabilityList) == 0 ? 0 : Find(CapabilitiesPointer, id);

        /// <summary>
        /// The next capability with <paramref name="id"/> after the one at <paramref name="capability"/>, or 0 (#61: virtio has
        /// one for each structure). A caller that loops must count, since a device's list may too.
        /// </summary>
        public ulong NextCapability(ulong capability, byte id) => Find(capability + 1, id);

        // From the capability the pointer at `pointer` names.
        private ulong Find(ulong pointer, byte id)
        {
            ulong at = Space.Read8(pointer) & 0xFCu;
            for (var hops = 0; at != 0 && hops < MaxCapabilities; hops++)
            {
                if (Space.Read8(at) == id)
                    return at;
                at = Space.Read8(at + 1) & 0xFCu;
            }

            return 0;
        }

        /// <summary>
        /// Points the function's MSI capability at <paramref name="address"/> with <paramref name="data"/> (an
        /// <see cref="Irq"/>'s MSI), one vector, and turns MSI on. <see cref="Status.NotFound"/> without an MSI capability;
        /// <see cref="Status.InvalidArgument"/> for an address above 4 GiB on a 32-bit capability.
        /// </summary>
        public Status EnableMsi(ulong address, uint data)
        {
            var capability = FindCapability(CapabilityMsi);
            if (capability == 0)
                return Status.NotFound;
            var control = Space.Read16(capability + 2);
            var is64 = (control & Msi64Bit) != 0;
            if (!is64 && address >> 32 != 0)
                return Status.InvalidArgument;
            Space.Write32(capability + 4, (uint)address);
            if (is64)
                Space.Write32(capability + 8, (uint)(address >> 32));
            Space.Write16(capability + (is64 ? 12UL : 8UL), (ushort)data);
            Space.Write16(capability + 2, (ushort)((control & ~MsiMultipleEnable) | MsiEnable));
            return Status.Ok;
        }

        /// <summary>
        /// The BAR holding the function's MSI-X table, and the table's offset in it; false without an MSI-X capability.
        /// Map that BAR, then call <see cref="EnableMsiX"/>.
        /// </summary>
        public bool TryFindMsiXTable(out int barIndex, out ulong tableOffset, out int entries)
        {
            barIndex = 0;
            tableOffset = 0;
            entries = 0;
            var capability = FindCapability(CapabilityMsiX);
            if (capability == 0)
                return false;
            var table = Space.Read32(capability + 4);
            barIndex = (int)(table & 7);
            tableOffset = table & ~7u;
            entries = (Space.Read16(capability + 2) & 0x7FF) + 1;
            return true;
        }

        /// <summary>
        /// Writes MSI-X table entry <paramref name="entry"/> in <paramref name="tableBar"/> (the block of the BAR
        /// <see cref="TryFindMsiXTable"/> named) with <paramref name="address"/> and <paramref name="data"/>, unmasks it, and
        /// turns MSI-X on. <see cref="Status.NotFound"/> without MSI-X; <see cref="Status.InvalidArgument"/> for an entry
        /// past the table.
        /// </summary>
        public Status EnableMsiX(RegisterBlock tableBar, int entry, ulong address, uint data)
        {
            if (!TryFindMsiXTable(out _, out var tableOffset, out var entries))
                return Status.NotFound;
            if (entry < 0 || entry >= entries)
                return Status.InvalidArgument;
            var capability = FindCapability(CapabilityMsiX);
            var control = Space.Read16(capability + 2);
            Space.Write16(capability + 2, (ushort)(control | MsiXFunctionMask));
            var at = tableOffset + (ulong)entry * MsiXEntryBytes;
            tableBar.Write32(at, (uint)address);
            tableBar.Write32(at + 4, (uint)(address >> 32));
            tableBar.Write32(at + 8, data);
            tableBar.Write32(at + 12, tableBar.Read32(at + 12) & ~MsiXVectorMasked);
            Space.Write16(capability + 2, (ushort)((control | MsiXEnable) & ~MsiXFunctionMask));
            return Status.Ok;
        }

        // Whether BAR `index` is the upper half of a 64-bit memory BAR below it.
        private bool IsUpperHalf(int index)
        {
            if (index == 0)
                return false;
            var below = Space.Read32(FirstBar + 4 * (ulong)(index - 1));
            return (below & 1) == 0 && ((below >> 1) & 3) == 2 && !IsUpperHalf(index - 1);
        }
    }
}
