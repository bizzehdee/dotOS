#nullable enable

using System.Collections.Generic;

namespace DotKernel.Drivers.Pci
{
    /// <summary>A memory or I/O BAR: where the firmware put it, and how big it is.</summary>
    internal readonly struct PciRange
    {
        public PciRange(int index, ulong address, ulong size, bool isIo, bool is64Bit = false, bool isPrefetchable = false)
        {
            Is64Bit = is64Bit;
            IsPrefetchable = isPrefetchable;
            Index = index;
            Address = address;
            Size = size;
            IsIo = isIo;
        }

        public int Index { get; }

        public ulong Address { get; }

        public ulong Size { get; }

        public bool IsIo { get; }

        public bool Is64Bit { get; }

        public bool IsPrefetchable { get; }
    }

    /// <summary>Addresses a bridge passes on (#66), first to last; empty when it passes none.</summary>
    internal readonly struct PciWindow
    {
        public PciWindow(ulong first, ulong last)
        {
            First = first;
            Last = last;
        }

        public ulong First { get; }

        public ulong Last { get; }

        public bool Exists => First != 0 && Last > First;
    }

    /// <summary>One PCI function found on a bus.</summary>
    internal sealed class PciFunction
    {
        public uint Bus { get; set; }

        public uint Device { get; set; }

        public uint Function { get; set; }

        public ushort Vendor { get; set; }

        public ushort DeviceId { get; set; }

        public uint ClassCode { get; set; }

        public bool IsBridge { get; set; }

        /// <summary>A bridge's: the bus behind it.</summary>
        public uint SecondaryBus { get; set; }

        /// <summary>A bridge's: the memory that it passes on to the bus behind it (#66), and the part for prefetchable memory.</summary>
        public PciWindow Memory { get; set; }

        public PciWindow Prefetchable { get; set; }

        /// <summary>A PCI Express bridge's (#72): where its capability is when the port has a hot-plug slot behind it; otherwise 0.</summary>
        public ulong HotPlugAt { get; set; }

        /// <summary>BARs that the function has but the firmware gave no address (#66).</summary>
        public List<PciRange> Unassigned { get; } = new List<PciRange>();

        /// <summary>Device's number for it once it is reported; 0 before.</summary>
        public ulong Child { get; set; }

        /// <summary>The interrupt pin it uses, 1 for INTA; 0 for none.</summary>
        public uint InterruptPin { get; set; }

        /// <summary>Whether it can send MSIs or MSI-Xs, so that it needs no line.</summary>
        public bool HasMessages { get; set; }

        public List<PciRange> Bars { get; } = new List<PciRange>();

        /// <summary>Bus, device and function as the requester id the function puts on its DMA and MSI writes.</summary>
        public uint RequesterId => Bus << 8 | Device << 3 | Function;

        /// <summary>Its offset in the ECAM window, from the window's first bus.</summary>
        public ulong Offset(uint firstBus) => (ulong)(Bus - firstBus) << 20 | (ulong)Device << 15 | (ulong)Function << 12;

        public string[] Keys()
        {
            var keys = new string[4];
            keys[0] = "pci:" + Hex(Vendor, 4) + ":" + Hex(DeviceId, 4);
            keys[1] = "pci-class:" + Hex(ClassCode >> 16, 2) + ":" + Hex((ClassCode >> 8) & 0xFF, 2) + ":" + Hex(ClassCode & 0xFF, 2);
            keys[2] = "pci-class:" + Hex(ClassCode >> 16, 2) + ":" + Hex((ClassCode >> 8) & 0xFF, 2);
            keys[3] = "pci-class:" + Hex(ClassCode >> 16, 2);
            return keys;
        }

        private static string Hex(uint value, int digits)
        {
            const string alphabet = "0123456789abcdef";
            var chars = new char[digits];
            for (var i = digits - 1; i >= 0; i--)
            {
                chars[i] = alphabet[(int)(value & 0xF)];
                value >>= 4;
            }

            return new string(chars);
        }
    }

    /// <summary>An interrupt pin (0 for INTA) of a device on a bus.</summary>
    internal readonly struct PciPin
    {
        public PciPin(uint bus, uint device, uint pin)
        {
            Bus = bus;
            Device = device;
            Pin = pin;
        }

        public uint Bus { get; }

        public uint Device { get; }

        public uint Pin { get; }
    }

    /// <summary>
    /// Walks an ECAM window (#52; PCI Express Base Specification 6.0 section 7.2.2): every device of every bus in range, and
    /// every function of a multi-function device (header type bit 7). A type 0 function's BARs are sized by writing all
    /// ones with memory and I/O decoding off, then put back. Every function's wired interrupt is turned off (#65): a driver
    /// that uses it turns it on. Bridges are found but not walked: bus numbering waits for a later task. Pure over a <see cref="RegisterBlock"/>: tested on the host against a simulated window.
    /// </summary>
    internal static class PciEnumerator
    {
        private const uint NoVendor = 0xFFFF;
        private const ulong Command = 0x04;
        private const ushort DecodeBits = 0x3;
        private const ulong FirstBar = 0x10;
        private const int Type0Bars = 6;
        private const int Type1Bars = 2;
        private const ulong Status = 0x06;
        private const ushort HasCapabilities = 1 << 4;
        private const ushort InterruptDisable = 1 << 10;
        private const ulong SecondaryBus = 0x19;
        private const ulong FirstCapability = 0x34;
        private const ulong InterruptPin = 0x3D;
        private const byte LastPin = 4;
        private const byte Msi = 0x05;
        private const byte MsiX = 0x11;
        private const int MostCapabilities = 48;

        /// <summary>
        /// Where <paramref name="function"/>'s pin can be routed (#65), the nearest first: at the device itself, then at each bridge
        /// above it, whose pin it becomes (PCI-to-PCI Bridge Architecture Specification 1.2, section 9.1).
        /// </summary>
        public static List<PciPin> Pins(List<PciFunction> functions, PciFunction function)
        {
            var pins = new List<PciPin>();
            var at = function;
            var pin = function.InterruptPin - 1;
            // No bus is passed twice, whatever the bridges say.
            for (var hops = 0; function.InterruptPin != 0 && at != null && hops < functions.Count; hops++)
            {
                pins.Add(new PciPin(at.Bus, at.Device, pin));
                pin = (pin + at.Device) % LastPin;
                PciFunction? bridge = null;
                foreach (var other in functions)
                {
                    if (other.IsBridge && other.SecondaryBus == at.Bus && other.Bus < at.Bus)
                        bridge = other;
                }

                at = bridge;
            }

            return pins;
        }

        public static List<PciFunction> Enumerate(RegisterBlock window, uint firstBus, uint lastBus)
        {
            var functions = new List<PciFunction>();
            for (var bus = firstBus; bus <= lastBus && (ulong)(bus - firstBus + 1) << 20 <= window.Length; bus++)
            {
                for (uint device = 0; device < 32; device++)
                {
                    for (uint function = 0; function < 8; function++)
                    {
                        var at = (ulong)(bus - firstBus) << 20 | (ulong)device << 15 | (ulong)function << 12;
                        var found = Read(window, at, bus, device, function, out var isMultiple);
                        if (found != null)
                            functions.Add(found);
                        if (function == 0 && !isMultiple)
                            break;
                    }
                }
            }

            return functions;
        }

        /// <summary>
        /// The function whose configuration space is at <paramref name="at"/>, null when there is none, and whether its device has
        /// more than one.
        /// </summary>
        public static PciFunction? Read(RegisterBlock window, ulong at, uint bus, uint device, uint function, out bool isMultiple)
        {
            isMultiple = false;
            var id = window.Read32(at);
            if ((id & 0xFFFF) == NoVendor)
                return null;
            var header = window.Read8(at + 0x0E);
            isMultiple = (header & 0x80) != 0;
            var found = new PciFunction
            {
                Bus = bus, Device = device, Function = function, Vendor = (ushort)id, DeviceId = (ushort)(id >> 16),
                ClassCode = window.Read32(at + 0x08) >> 8, IsBridge = (header & 0x7F) == 1,
            };
            if ((header & 0x7F) == 0)
                SizeBars(window, at, found, Type0Bars);
            if (found.IsBridge)
                ReadBridge(window, at, found);
            // Other bridges are left alone: while its BARs are sized a bridge passes nothing on, and the framebuffer may be behind it.
            if (found.HotPlugAt != 0)
                SizeBars(window, at, found, Type1Bars);
            var pin = window.Read8(at + InterruptPin);
            found.InterruptPin = pin <= LastPin ? pin : 0u;
            found.HasMessages = FindCapability(window, at, Msi, MsiX) != 0;
            window.Write16(at + Command, (ushort)(window.Read16(at + Command) | InterruptDisable));
            return found;
        }

        // PCI-to-PCI Bridge Architecture Specification 1.2, section 3.2.5: each window in units of 1 MiB, the prefetchable one with
        // upper halves when its lowest bits say so.
        private static void ReadBridge(RegisterBlock window, ulong at, PciFunction bridge)
        {
            const uint units = 0xFFF0;
            const ulong rest = 0xF_FFFF;
            bridge.SecondaryBus = window.Read8(at + SecondaryBus);
            var express = FindCapability(window, at, PciePort.Capability, PciePort.Capability);
            if (express != 0 && PciePort.HasHotPlugSlot(window, at + express))
                bridge.HotPlugAt = express;
            bridge.Memory = new PciWindow((ulong)(window.Read16(at + 0x20) & units) << 16, (ulong)(window.Read16(at + 0x22) & units) << 16 | rest);
            var first = window.Read16(at + 0x24);
            var isWide = (first & 0xF) == 1;
            bridge.Prefetchable = new PciWindow((ulong)(first & units) << 16 | (isWide ? (ulong)window.Read32(at + 0x28) << 32 : 0),
                (ulong)(window.Read16(at + 0x26) & units) << 16 | rest | (isWide ? (ulong)window.Read32(at + 0x2C) << 32 : 0));
        }

        // From the function's start; 0 when it has neither.
        private static ulong FindCapability(RegisterBlock window, ulong at, byte one, byte other)
        {
            if ((window.Read16(at + Status) & HasCapabilities) == 0)
                return 0;
            ulong capability = window.Read8(at + FirstCapability) & 0xFCu;
            for (var i = 0; capability != 0 && i < MostCapabilities; i++)
            {
                var id = window.Read8(at + capability);
                if (id == one || id == other)
                    return capability;
                capability = window.Read8(at + capability + 1) & 0xFCu;
            }

            return 0;
        }

        private static void SizeBars(RegisterBlock window, ulong at, PciFunction function, int bars)
        {
            var command = window.Read16(at + Command);
            window.Write16(at + Command, (ushort)(command & ~DecodeBits));
            for (var index = 0; index < bars; index++)
            {
                var register = at + FirstBar + 4 * (ulong)index;
                var original = window.Read32(register);
                window.Write32(register, 0xFFFF_FFFF);
                var mask = window.Read32(register);
                window.Write32(register, original);
                if (mask == 0)
                    continue;

                if ((original & 1) != 0)
                {
                    var ioSize = ~(mask & ~3u) + 1 & 0xFFFF;
                    function.Bars.Add(new PciRange(index, original & ~3u, ioSize, true));
                    continue;
                }

                var is64 = ((original >> 1) & 3) == 2;
                ulong address = original & ~0xFu;
                ulong sizeMask = mask & ~0xFu;
                if (is64 && index + 1 < bars)
                {
                    var high = at + FirstBar + 4 * (ulong)(index + 1);
                    var originalHigh = window.Read32(high);
                    window.Write32(high, 0xFFFF_FFFF);
                    var maskHigh = window.Read32(high);
                    window.Write32(high, originalHigh);
                    address |= (ulong)originalHigh << 32;
                    sizeMask |= (ulong)maskHigh << 32;
                }
                else
                {
                    sizeMask |= 0xFFFF_FFFF_0000_0000;
                }

                var size = ~sizeMask + 1;
                if (size != 0)
                    (address != 0 ? function.Bars : function.Unassigned).Add(new PciRange(index, address, size, false, is64, (original & 8) != 0));
                if (is64)
                    index++;
            }

            window.Write16(at + Command, command);
        }
    }
}
