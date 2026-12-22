using DotKernel.Abi;
using DotKernel.Core.Boot;
using DotKernel.Core.Caps;
using DotKernel.Core.Mm;
using DotKernel.Core.Sync;
using DotKernel.Core.Threading;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Hardware
{
    /// <summary>
    /// The ACPI subsystem's way to the hardware its firmware's code names (#63), carved from the hardware root. Its holder
    /// asks for one access at a time (FirmwareRegionAccess, 86), which the kernel checks and does itself. So nothing is mapped
    /// into the holder and no port is opened to it, and firmware's code can share registers with the driver that holds them.
    /// <see cref="HardwareRules"/> has the rules.
    /// </summary>
    internal sealed unsafe class FirmwareRegions : KernelObject
    {
        private const int MaxWindows = 16;
        private const ulong FunctionBytes = 4096;
        private const int BusShift = 20;
        private const int SegmentShift = 28;
        private const ulong MaxSegment = 0xFFFF;

        private static SpinLock s_lock;
        private static bool s_prepared;
        private static int s_windowCount;
        private static Windows s_windows;

        [KernelAllocates]
        private FirmwareRegions()
        {
        }

        public override ObjectType Type => ObjectType.FirmwareRegions;

        /// <summary>Null when there is no memory for the page the accesses go through.</summary>
        [KernelAllocates]
        public static FirmwareRegions TryCreate()
        {
            var state = SpinLock.Acquire(ref s_lock);
            if (!s_prepared && PhysicalAccess.TryPrepare())
            {
                FindWindows();
                s_prepared = true;
            }

            var ready = s_prepared;
            SpinLock.Release(ref s_lock, state);
            return ready ? new FirmwareRegions() : null;
        }

        /// <summary>
        /// FirmwareRegionAccess(regions, <see cref="FirmwareAccess"/>, address, value): reads or writes 1, 2, 4 or 8 bytes,
        /// naturally aligned. <see cref="Status.MissingRights"/> when the rules refuse it, <see cref="Status.NotFound"/> for a PCI
        /// function in no window, <see cref="Status.InvalidAddress"/> when no device answers.
        /// </summary>
        public static Status Access(KernelThread self, ulong handle, ulong what, ulong address, ulong value, out ulong result)
        {
            result = 0;
            var bytes = (what >> FirmwareAccess.BytesShift) & FirmwareAccess.BytesMask;
            var write = (what & FirmwareAccess.Write) != 0;
            if ((what & ~FirmwareAccess.Known) != 0 || (bytes != 1 && bytes != 2 && bytes != 4 && bytes != 8))
                return Status.InvalidArgument;
            var status = self.Process.Capabilities.Lookup(handle, ObjectType.FirmwareRegions, write ? Rights.Write : Rights.Read, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            target.Release();               // it has no state to keep

            switch (what & FirmwareAccess.SpaceMask)
            {
                case FirmwareSpace.Memory:
                    if (address % bytes != 0)
                        return Status.InvalidArgument;
                    status = Memory(address, bytes, write, ref value);
                    break;
                case FirmwareSpace.Ports:
                    status = Ports(address, bytes, write, ref value);
                    break;
                case FirmwareSpace.PciConfig:
                    if (address % bytes != 0)
                        return Status.InvalidArgument;
                    status = TryFindFunction(address, out var physical) ? Configuration(physical, bytes, write, ref value) : Status.NotFound;
                    break;
                default:
                    return Status.InvalidArgument;
            }

            result = status == Status.Ok && !write ? value : 0;
            return status;
        }

        private static Status Memory(ulong address, ulong bytes, bool write, ref ulong value)
        {
            // Configuration space reached by its address keeps configuration space's rules.
            if (IsInWindow(address))
                return Configuration(address, bytes, write, ref value);
            var page = HardwareRegistry.ClassifyFirmware(address & ~(HardwareRules.PageBytes - 1));
            if (page == FirmwarePage.Refused || (write && page == FirmwarePage.ReadOnlyMemory))
                return Status.MissingRights;
            return PhysicalAccess.TryAccess(address, (int)bytes, write, isDevice: page == FirmwarePage.Device, ref value) ? Status.Ok : Status.InvalidAddress;
        }

        private static Status Configuration(ulong physical, ulong bytes, bool write, ref ulong value)
        {
            // Bridges need not take 8 bytes at once.
            if (bytes == 8)
                return Status.InvalidArgument;
            if ((write && !HardwareRules.MayWritePci(physical % FunctionBytes, bytes)) || !HardwareRegistry.IsConfigurationPage(physical & ~(HardwareRules.PageBytes - 1)))
                return Status.MissingRights;
            return PhysicalAccess.TryAccess(physical, (int)bytes, write, isDevice: true, ref value) ? Status.Ok : Status.InvalidAddress;
        }

        private static Status Ports(ulong address, ulong bytes, bool write, ref ulong value)
        {
            if (!HalCpu.HasIoPorts)
                return Status.NotImplemented;
            if (bytes == 8 || address > ushort.MaxValue)
                return Status.InvalidArgument;
            if (!HardwareRegistry.MayFirmwareUsePorts(address, bytes))
                return Status.MissingRights;
            if (write)
                HalCpu.WritePort((ushort)address, (int)bytes, (uint)value);
            else
                value = HalCpu.ReadPort((ushort)address, (int)bytes);
            return Status.Ok;
        }

        private static bool TryFindFunction(ulong address, out ulong physical)
        {
            var segment = address >> SegmentShift;
            var inSegment = address & ((1UL << SegmentShift) - 1);
            var bus = inSegment >> BusShift;
            physical = 0;
            if (segment > MaxSegment)
                return false;
            fixed (Windows* windows = &s_windows)
            {
                for (var i = 0; i < s_windowCount; i++)
                {
                    if (windows->Segment[i] != segment || bus < windows->FirstBus[i] || bus > windows->LastBus[i])
                        continue;
                    physical = windows->Base[i] + inSegment;
                    return true;
                }
            }

            return false;
        }

        private static bool IsInWindow(ulong physical)
        {
            fixed (Windows* windows = &s_windows)
            {
                for (var i = 0; i < s_windowCount; i++)
                {
                    var offset = physical - windows->Base[i];
                    if (physical >= windows->Base[i] && offset >> BusShift >= windows->FirstBus[i] && offset >> BusShift <= windows->LastBus[i])
                        return true;
                }
            }

            return false;
        }

        // The MCFG's entries (PCI Firmware Specification 3.2, 4.1.2): the address bus 0 would have, the segment, the first and last bus.
        private static void FindWindows()
        {
            const uint signature = 0x4746_434D;     // "MCFG"
            const uint firstEntry = 44;
            const uint entryBytes = 16;
            const ulong highest = 1UL << 48;
            if (!FirmwareTables.TryOpenAcpi(out var tables, out _) || !tables.TryFind(signature, out var table, out var length))
                return;
            fixed (Windows* windows = &s_windows)
            {
                for (ulong at = firstEntry; at + entryBytes <= length && s_windowCount < MaxWindows; at += entryBytes)
                {
                    var entry = table + at;
                    var start = *(ulong*)entry;
                    if (start == 0 || start % (1UL << BusShift) != 0 || start >= highest || entry[10] > entry[11])
                        continue;
                    windows->Base[s_windowCount] = start;
                    windows->Segment[s_windowCount] = *(ushort*)(entry + 8);
                    windows->FirstBus[s_windowCount] = entry[10];
                    windows->LastBus[s_windowCount] = entry[11];
                    s_windowCount++;
                }
            }
        }

        private struct Windows
        {
            public fixed ulong Base[MaxWindows];
            public fixed ushort Segment[MaxWindows];
            public fixed byte FirstBus[MaxWindows];
            public fixed byte LastBus[MaxWindows];
        }
    }
}
