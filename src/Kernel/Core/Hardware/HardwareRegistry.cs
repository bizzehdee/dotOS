using DotKernel.Core.Interrupts;
using DotKernel.Core.Sync;
using DotKernel.Hal.Limine;

namespace DotKernel.Core.Hardware
{
    /// <summary>
    /// What hardware is spoken for (#54): the firmware memory map, kept from boot; the MMIO ranges and I/O ports the kernel
    /// drives itself, recorded as it maps or claims them; and every live carved MMIO region, port range and IRQ line, so
    /// none is given twice. Fixed tables, under one lock; <see cref="HardwareRules"/> decides.
    /// </summary>
    internal static unsafe class HardwareRegistry
    {
        private const int MaxMap = 128;
        private const int MaxKernel = 32;
        private const int MaxTaken = 256;

        private static SpinLock s_lock;
        private static Table s_map;
        private static Table s_kernelMmio;
        private static Table s_kernelPorts;
        private static Table s_mmio;
        private static Table s_ports;
        private static Table s_lines;
        private static Table s_devices;

        /// <summary>Keeps the memory map's ranges and types. Before PhysicalMemory.ReclaimBootloaderMemory.</summary>
        public static void CaptureMemoryMap(MemoryMapResponse* map)
        {
            if (map == null)
                return;
            fixed (Table* table = &s_map)
            {
                for (ulong i = 0; i < map->EntryCount && table->Count < MaxMap; i++)
                {
                    var entry = map->Entries[i];
                    if (entry != null && entry->Length != 0)
                        Add(table, MaxMap, entry->Base, entry->Length, (ulong)entry->Type);
                }
            }
        }

        /// <summary>A range of device registers the kernel drives itself (KernelAddressSpace.MapDevice): never carved.</summary>
        public static void ReserveKernelMmio(ulong physicalBase, ulong bytes)
        {
            var state = SpinLock.Acquire(ref s_lock);
            fixed (Table* table = &s_kernelMmio)
                Add(table, MaxKernel, physicalBase & ~(HardwareRules.PageBytes - 1), (bytes + (physicalBase & (HardwareRules.PageBytes - 1)) + HardwareRules.PageBytes - 1) & ~(HardwareRules.PageBytes - 1), 0);
            SpinLock.Release(ref s_lock, state);
        }

        /// <summary>Records the ports the HAL drives (x86), once the platform is up and before any process runs.</summary>
        public static void ReserveHalPorts()
        {
            for (var i = 0; HalCpu.TryGetKernelPorts(i, out var first, out var count); i++)
            {
                if (count != 0)
                    ReserveKernelPorts(first, count);
            }
        }

        /// <summary>The first range of registers the kernel drives itself, for the test that carving it is refused; 0 when none.</summary>
        public static ulong FirstKernelMmio
        {
            get
            {
                fixed (Table* table = &s_kernelMmio)
                    return table->Count > 0 ? table->Ranges[0].Base : 0;
            }
        }

        /// <summary>I/O ports the kernel uses itself (x86): never carved.</summary>
        public static void ReserveKernelPorts(ulong first, ulong count)
        {
            var state = SpinLock.Acquire(ref s_lock);
            fixed (Table* table = &s_kernelPorts)
                Add(table, MaxKernel, first, count, 0);
            SpinLock.Release(ref s_lock, state);
        }

        /// <summary>Takes [base, base + bytes) for a new MMIO region when the rules allow it; whether it may be written too.</summary>
        public static MmioVerdict TryTakeMmio(ulong physicalBase, ulong bytes)
        {
            var state = SpinLock.Acquire(ref s_lock);
            MmioVerdict verdict;
            fixed (Table* map = &s_map)
            fixed (Table* kernel = &s_kernelMmio)
            fixed (Table* taken = &s_mmio)
            {
                verdict = HardwareRules.Classify(physicalBase, bytes, map->Ranges, map->Count, kernel->Ranges, kernel->Count);
                if (verdict != MmioVerdict.Refused)
                    verdict = HardwareRules.Classify(physicalBase, bytes, null, 0, taken->Ranges, taken->Count) == MmioVerdict.Refused ? MmioVerdict.Refused : verdict;
                if (verdict != MmioVerdict.Refused && !Add(taken, MaxTaken, physicalBase, bytes, 0))
                    verdict = MmioVerdict.Refused;
            }

            SpinLock.Release(ref s_lock, state);
            return verdict;
        }

        /// <summary>Whether the memory map keeps the whole range from everybody's use: reserved, or not memory at all (#73).</summary>
        public static bool IsKeptFromUse(ulong physicalBase, ulong bytes)
        {
            fixed (Table* map = &s_map)
                return HardwareRules.Classify(physicalBase, bytes, map->Ranges, map->Count, null, 0) == MmioVerdict.Allowed;
        }

        /// <summary>How firmware's code may reach the page at <paramref name="page"/> (#63).</summary>
        public static FirmwarePage ClassifyFirmware(ulong page)
        {
            var state = SpinLock.Acquire(ref s_lock);
            FirmwarePage verdict;
            fixed (Table* map = &s_map)
            fixed (Table* kernel = &s_kernelMmio)
            fixed (Table* taken = &s_mmio)
                verdict = HardwareRules.ClassifyFirmware(page, map->Ranges, map->Count, kernel->Ranges, kernel->Count, taken->Ranges, taken->Count);
            SpinLock.Release(ref s_lock, state);
            return verdict;
        }

        /// <summary>
        /// Whether a page a PCI configuration window names is registers and not memory (#63). Drivers and the kernel may hold it:
        /// configuration space is shared.
        /// </summary>
        public static bool IsConfigurationPage(ulong page)
        {
            fixed (Table* map = &s_map)
                return HardwareRules.ClassifyFirmware(page, map->Ranges, map->Count, null, 0, null, 0) == FirmwarePage.Device;
        }

        /// <summary>Whether firmware's code may use these ports (#63): shared with drivers, but never the kernel's, POST codes excepted.</summary>
        public static bool MayFirmwareUsePorts(ulong first, ulong count)
        {
            const ulong postCodes = 0x80;
            if (first + count > 0x1_0000 || HardwareRules.IsProtectedPort(first, count))
                return false;
            if (first == postCodes && count == 1)
                return true;
            fixed (Table* kernel = &s_kernelPorts)
                return HardwareRules.IsFree(first, count, kernel->Ranges, kernel->Count);
        }

        public static void ReleaseMmio(ulong physicalBase) => Remove(ref s_mmio, physicalBase);

        /// <summary>Takes ports [first, first + count) unless the kernel or another range has any of them.</summary>
        public static bool TryTakePorts(ulong first, ulong count)
        {
            var state = SpinLock.Acquire(ref s_lock);
            bool ok;
            fixed (Table* kernel = &s_kernelPorts)
            fixed (Table* taken = &s_ports)
            {
                ok = first + count <= 0x1_0000 && HardwareRules.IsFree(first, count, kernel->Ranges, kernel->Count)
                    && HardwareRules.IsFree(first, count, taken->Ranges, taken->Count) && Add(taken, MaxTaken, first, count, 0);
            }

            SpinLock.Release(ref s_lock, state);
            return ok;
        }

        public static void ReleasePorts(ulong first) => Remove(ref s_ports, first);

        /// <summary>
        /// Takes a wired IRQ line unless the kernel has registered it, or another handler holds it and
        /// <see cref="HardwareRules.TryShareLine"/> refuses to share it (#65).
        /// </summary>
        public static bool TryTakeLine(uint number, bool activeLow, bool shared)
        {
            var use = HardwareRules.LineUse(activeLow, shared);
            var state = SpinLock.Acquire(ref s_lock);
            var ok = false;
            var held = false;
            fixed (Table* taken = &s_lines)
            {
                for (var i = 0; i < taken->Count && !held; i++)
                {
                    held = taken->Ranges[i].Base == number;
                    ok = held && HardwareRules.TryShareLine(ref taken->Ranges[i].Type, use);
                }

                // A line that no driver holds and yet has a handler is the kernel's.
                if (!held)
                    ok = !InterruptDispatcher.IsRegistered(number) && Add(taken, MaxTaken, number, 1, use);
            }

            SpinLock.Release(ref s_lock, state);
            return ok;
        }

        /// <summary>One holder of the line gives it up; the last frees it.</summary>
        public static void ReleaseLine(uint number)
        {
            var state = SpinLock.Acquire(ref s_lock);
            fixed (Table* taken = &s_lines)
            {
                for (var i = 0; i < taken->Count; i++)
                {
                    if (taken->Ranges[i].Base != number)
                        continue;
                    if (!HardwareRules.LeaveLine(ref taken->Ranges[i].Type))
                        RemoveAt(taken, i);
                    break;
                }
            }

            SpinLock.Release(ref s_lock, state);
        }

        /// <summary>Takes a requester id for a DeviceGrant (#53) unless another grant holds it.</summary>
        public static bool TryTakeDevice(uint requesterId)
        {
            var state = SpinLock.Acquire(ref s_lock);
            bool ok;
            fixed (Table* taken = &s_devices)
                ok = HardwareRules.IsFree(requesterId, 1, taken->Ranges, taken->Count) && Add(taken, MaxTaken, requesterId, 1, 0);
            SpinLock.Release(ref s_lock, state);
            return ok;
        }

        public static void ReleaseDevice(uint requesterId) => Remove(ref s_devices, requesterId);

        private static bool Add(Table* table, int capacity, ulong first, ulong length, ulong type)
        {
            if (table->Count >= capacity)
                return false;
            var entry = &table->Ranges[table->Count];
            entry->Base = first;
            entry->Length = length;
            entry->Type = type;
            table->Count++;
            return true;
        }

        private static void Remove(ref Table table, ulong first)
        {
            var state = SpinLock.Acquire(ref s_lock);
            fixed (Table* t = &table)
            {
                for (var i = 0; i < t->Count; i++)
                {
                    if (t->Ranges[i].Base != first)
                        continue;
                    RemoveAt(t, i);
                    break;
                }
            }

            SpinLock.Release(ref s_lock, state);
        }

        private static void RemoveAt(Table* table, int index)
        {
            table->Count--;
            table->Ranges[index] = table->Ranges[table->Count];
        }

        // Ranges as MemoryRange triples (base, length, type) in fixed storage.
        private struct Table
        {
            private fixed ulong _words[MaxTaken * 3];
            public int Count;

            public MemoryRange* Ranges
            {
                get
                {
                    fixed (ulong* words = _words)
                        return (MemoryRange*)words;
                }
            }
        }
    }
}
