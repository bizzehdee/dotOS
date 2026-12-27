#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.Drivers.Pci
{
    /// <summary>
    /// The functions behind one host bridge as cards come and go (#66). The firmware gave each bridge below it bus numbers and memory
    /// windows at boot; a new card gets addresses from what is free in its bridge's. Pure over <see cref="RegisterBlock"/>s, for the
    /// host tests.
    /// </summary>
    internal sealed class PciSlots
    {
        private const uint FunctionsInDevice = 8;
        private const ulong Command = 0x04;
        private const ulong FirstBar = 0x10;
        private const ushort MemoryAndMaster = 0x6;
        private const ulong Page = 4096;
        private const ulong Below4GiB = 0xFFFF_FFFF;

        private readonly Func<uint, RegisterBlock?> _open;
        private readonly Action<RegisterBlock> _close;
        private readonly Action<string> _log;

        /// <param name="open">Maps the configuration page of a requester id; null when it cannot be had.</param>
        public PciSlots(List<PciFunction> functions, Func<uint, RegisterBlock?> open, Action<RegisterBlock> close, Action<string> log)
        {
            Functions = functions;
            _open = open;
            _close = close;
            _log = log;
        }

        /// <summary>Every function known, bridges too.</summary>
        public List<PciFunction> Functions { get; }

        /// <summary>
        /// Compares the slot with what is known. <paramref name="gone"/> is no longer in <see cref="Functions"/>, and what is new is.
        /// While something has gone, nothing new is taken: its addresses may be those of the old, so the slot is to be checked again.
        /// A known function whose page cannot be had is there: its driver has it, and was asked before (<c>IDriverControl.HasDevice</c>).
        /// </summary>
        public bool TryCheck(uint bus, uint device, out List<PciFunction> gone, out List<PciFunction> added)
        {
            gone = new List<PciFunction>();
            added = new List<PciFunction>();
            var there = new List<uint>();
            var isSameCard = false;
            for (uint function = 0; function < FunctionsInDevice; function++)
            {
                var id = bus << 8 | device << 3 | function;
                var known = Find(id);
                // Nothing comes beside a function that stayed, and a device with only one may answer for all eight.
                if (known == null && isSameCard)
                    continue;
                var page = _open(id);
                if (page == null && known == null)
                    return false;
                if (page == null)
                {
                    isSameCard = true;
                    continue;
                }

                var isThere = (page.Read32(0) & 0xFFFF) != 0xFFFF;
                var isMultiple = isThere && (page.Read8(0x0E) & 0x80) != 0;
                if (known != null && (!isThere || IsAnother(page, known)))
                    Take(known, gone);
                if (isThere && Find(id) == null)
                    there.Add(id);
                _close(page);
                if (function != 0 || isMultiple)
                    continue;
                for (var other = id + 1; other < id + FunctionsInDevice; other++)
                {
                    if (Find(other) is PciFunction left)
                        Take(left, gone);
                }

                break;
            }

            for (var i = 0; gone.Count == 0 && i < there.Count; i++)
            {
                var page = _open(there[i]);
                if (page == null)
                    return false;
                var found = PciEnumerator.Read(page, 0, bus, device, there[i] & 7, out _);
                if (found != null && TryPlace(page, 0, found))
                {
                    Functions.Add(found);
                    added.Add(found);
                }

                _close(page);
            }

            return true;
        }

        /// <summary>Everything in the slot, and behind bridges in it, taken out of <see cref="Functions"/>.</summary>
        public List<PciFunction> Take(uint bus, uint device)
        {
            var taken = new List<PciFunction>();
            for (uint function = 0; function < FunctionsInDevice; function++)
            {
                if (Find(bus << 8 | device << 3 | function) is PciFunction known)
                    Take(known, taken);
            }

            return taken;
        }

        /// <summary>
        /// Gives a function's memory BARs that have none addresses in its bridge's windows, and has the bridges above pass them on.
        /// False when it cannot be used.
        /// </summary>
        public bool TryPlace(RegisterBlock page, ulong at, PciFunction function)
        {
            var name = function.Bus + ":" + function.Device + "." + function.Function;
            if (function.IsBridge)
            {
                _log("the bridge at " + name + " came without bus numbers and is not used");
                return false;
            }

            if (function.Unassigned.Count == 0)
                return true;
            var bridge = BridgeOf(function.Bus);
            if (bridge == null)
            {
                _log("the firmware left " + name + " without addresses");
                return false;
            }

            // The largest first, so that alignment wastes the least.
            while (function.Unassigned.Count != 0)
            {
                var largest = 0;
                for (var i = 1; i < function.Unassigned.Count; i++)
                    largest = function.Unassigned[i].Size > function.Unassigned[largest].Size ? i : largest;
                var bar = function.Unassigned[largest];
                if (!TryFindFree(bridge, function, bar, out var address))
                {
                    _log("no room for the registers of " + name);
                    return false;
                }

                function.Unassigned.RemoveAt(largest);
                function.Bars.Add(new PciRange(bar.Index, address, bar.Size, false, bar.Is64Bit, bar.IsPrefetchable));
                page.Write32(at + FirstBar + 4 * (ulong)bar.Index, (uint)address);
                if (bar.Is64Bit)
                    page.Write32(at + FirstBar + 4 * (ulong)(bar.Index + 1), (uint)(address >> 32));
            }

            return TryOpenBridges(bridge);
        }

        private bool TryFindFree(PciFunction bridge, PciFunction function, PciRange bar, out ulong address)
        {
            // Prefetchable windows are for prefetchable memory only; the other takes both.
            if (bar.IsPrefetchable && TryFindFree(bridge.Prefetchable, bridge, function, bar, out address))
                return true;
            return TryFindFree(bridge.Memory, bridge, function, bar, out address);
        }

        // Devices get whole pages, so that no two share one.
        private bool TryFindFree(PciWindow window, PciFunction bridge, PciFunction function, PciRange bar, out ulong address)
        {
            address = 0;
            if (!window.Exists)
                return false;
            var size = bar.Size < Page ? Page : bar.Size;
            var at = Up(window.First, size);
            while (at >= window.First && at <= window.Last && size - 1 <= window.Last - at && (bar.Is64Bit || at + (size - 1) <= Below4GiB))
            {
                if (!TryFindUser(bridge, function, at, size, out var last))
                {
                    address = at;
                    return true;
                }

                if (last >= window.Last)
                    return false;
                at = Up(last + 1, size);
            }

            return false;
        }

        // Whether anything uses [at, at + size), and the last address that it uses.
        private bool TryFindUser(PciFunction bridge, PciFunction placed, ulong at, ulong size, out ulong last)
        {
            last = 0;
            var isUsed = false;
            foreach (var function in Functions)
            {
                isUsed |= Overlaps(function, at, size, ref last);
                if (!function.IsBridge || function.Bus != bridge.SecondaryBus)
                    continue;
                isUsed |= Overlaps(function.Memory, at, size, ref last);
                isUsed |= Overlaps(function.Prefetchable, at, size, ref last);
            }

            return Overlaps(placed, at, size, ref last) || isUsed;
        }

        private static bool Overlaps(PciFunction function, ulong at, ulong size, ref ulong last)
        {
            var isUsed = false;
            foreach (var bar in function.Bars)
                isUsed |= !bar.IsIo && Overlaps(new PciWindow(bar.Address & ~(Page - 1), Up(bar.Address + bar.Size, Page) - 1), at, size, ref last);
            return isUsed;
        }

        private static bool Overlaps(PciWindow used, ulong at, ulong size, ref ulong last)
        {
            if (!used.Exists || at > used.Last || used.First > at + (size - 1))
                return false;
            last = used.Last > last ? used.Last : last;
            return true;
        }

        private static ulong Up(ulong address, ulong size) => (address + size - 1) & ~(size - 1);

        // The firmware may have left bridges closed that had nothing behind them.
        private bool TryOpenBridges(PciFunction bridge)
        {
            PciFunction? at = bridge;
            for (var hops = 0; at != null && hops < Functions.Count; hops++)
            {
                var page = _open(at.RequesterId);
                if (page == null)
                    return false;
                page.Write16(Command, (ushort)(page.Read16(Command) | MemoryAndMaster));
                _close(page);
                at = BridgeOf(at.Bus);
            }

            return true;
        }

        public PciFunction? BridgeOf(uint bus)
        {
            foreach (var function in Functions)
            {
                if (function.IsBridge && function.SecondaryBus == bus && function.Bus < bus)
                    return function;
            }

            return null;
        }

        private PciFunction? Find(uint requesterId)
        {
            foreach (var function in Functions)
            {
                if (function.RequesterId == requesterId)
                    return function;
            }

            return null;
        }

        // Another card, or the same one plugged in anew, which has lost its addresses.
        private static bool IsAnother(RegisterBlock page, PciFunction known)
        {
            if (page.Read32(0) != ((uint)known.DeviceId << 16 | known.Vendor))
                return true;
            foreach (var bar in known.Bars)
            {
                if (!bar.IsIo && (page.Read32(FirstBar + 4 * (ulong)bar.Index) & ~0xFu) != (uint)bar.Address)
                    return true;
            }

            return false;
        }

        private void Take(PciFunction function, List<PciFunction> taken)
        {
            if (!Functions.Remove(function))
                return;
            taken.Add(function);
            for (var i = Functions.Count - 1; function.IsBridge && i >= 0; i--)
            {
                // Each takes what is behind it as well, so the list may have become much shorter.
                if (i < Functions.Count && Functions[i].Bus == function.SecondaryBus && function.SecondaryBus > function.Bus)
                    Take(Functions[i], taken);
            }
        }
    }
}
