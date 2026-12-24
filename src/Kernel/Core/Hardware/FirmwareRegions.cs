using System.Threading;
using DotKernel.Abi;
using DotKernel.Core.Boot;
using DotKernel.Core.Caps;
using DotKernel.Core.Ipc;
using DotKernel.Core.Mm;
using DotKernel.Core.Sync;
using DotKernel.Core.Threading;
using DotKernel.Hal.Acpi;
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

        // What the FADT says of events (#66): the SCI, and where the FACS has the lock shared with the firmware; 0 without.
        private static bool s_hasLine;
        private static IrqLine s_line;
        private static ulong s_lockAddress;

        // The one that holds the global lock, which goes back when it ends.
        private static FirmwareRegions s_lockHolder;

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
                FindEvents();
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

        /// <summary>
        /// FirmwareEvent(regions, <see cref="FirmwareEventOperation"/>) (#66): the ACPI interrupt, or the global lock. The kernel takes
        /// the line and the lock's address from the firmware's tables, so the caller can name no other.
        /// <see cref="Status.NotImplemented"/> where the platform has none.
        /// </summary>
        [KernelAllocates]
        public static Status Event(KernelThread self, ulong handle, ulong operation, out ulong result)
        {
            result = 0;
            var table = self.Process.Capabilities;
            var status = table.Lookup(handle, ObjectType.FirmwareRegions, Rights.Write, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            switch (operation)
            {
                case FirmwareEventOperation.Interrupt:
                    status = Interrupt(table, out result);
                    break;
                case FirmwareEventOperation.TakeLock:
                    status = TakeLock((FirmwareRegions)target);
                    break;
                case FirmwareEventOperation.GiveLock:
                    status = GiveLock((FirmwareRegions)target, out var isAwaited);
                    result = isAwaited ? 1UL : 0;
                    break;
                default:
                    status = Status.InvalidArgument;
                    break;
            }

            target.Release();
            return status;
        }

        [KernelAllocates]
        private static Status Interrupt(CapabilityTable table, out ulong handle)
        {
            handle = 0;
            if (!s_hasLine)
                return Status.NotImplemented;
            // PCI devices may be on the line as well.
            var handler = IrqHandler.TryCarve(s_line, shared: s_line.Trigger == IrqTrigger.Level);
            if (handler == null)
                return Status.MissingRights;
            var status = CapabilityTree.Grant(table, handler, Rights.Bind, 0, out handle);
            handler.Release();
            return status;
        }

        private static Status TakeLock(FirmwareRegions self)
        {
            if (s_lockAddress == 0)
                return Status.NotImplemented;
            var state = SpinLock.Acquire(ref s_lock);
            var status = s_lockHolder == null ? Status.Ok : Status.AlreadyExists;
            if (status == Status.Ok)
            {
                if (Change(give: false))
                    s_lockHolder = self;
                else
                    status = Status.WouldBlock;
            }

            SpinLock.Release(ref s_lock, state);
            return status;
        }

        private static Status GiveLock(FirmwareRegions self, out bool isAwaited)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var isHeld = s_lockHolder == self;
            isAwaited = isHeld && Change(give: true);
            if (isHeld)
                s_lockHolder = null;
            SpinLock.Release(ref s_lock, state);
            return isHeld ? Status.Ok : Status.InvalidArgument;
        }

        // Firmware changes the word at any time, from system management mode or another processor.
        private static bool Change(bool give)
        {
            ref var word = ref *(int*)PhysicalMemory.Map(new PhysAddr(s_lockAddress));
            while (true)
            {
                var seen = HalCpu.LoadAcquire(ref word);
                bool result;
                var next = give ? HardwareRules.GiveLock((uint)seen, out result) : HardwareRules.TakeLock((uint)seen, out result);
                if (Interlocked.CompareExchange(ref word, (int)next, seen) == seen)
                    return result;
            }
        }

        protected override void Unreferenced()
        {
            GiveLock(this, out _);
            Kernel.Free(this);
        }

        private static void FindEvents()
        {
            const uint signature = 0x5343_4146;     // "FACS"
            const uint lengthOffset = 4;
            const uint lockOffset = 16;
            if (!FirmwareTables.TryOpenAcpi(out var tables, out _) || !tables.TryFind(Fadt.Signature, out var table, out var length))
                return;
            s_hasLine = Fadt.TryReadEventInterrupt(table, length, out var interrupt) && HalIrq.TryGetEventLine(interrupt, out s_line);

            // Only in memory that is the firmware's, which the direct map holds. The table is 64-byte aligned, so in one page.
            var facs = Fadt.ReadFacs(table, length);
            if (!s_hasLine || facs == 0 || facs % 64 != 0
                || HardwareRegistry.ClassifyFirmware(facs & ~(HardwareRules.PageBytes - 1)) != FirmwarePage.Memory)
                return;
            var at = (uint*)PhysicalMemory.Map(new PhysAddr(facs));
            if (at[0] == signature && at[lengthOffset / sizeof(uint)] >= lockOffset + sizeof(uint))
                s_lockAddress = facs + lockOffset;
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
