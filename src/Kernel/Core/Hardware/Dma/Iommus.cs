using DotKernel.Core.Debug;
using DotKernel.Core.Interrupts;
using DotKernel.Core.Mm;
using DotKernel.Core.Sync;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Hardware
{
    /// <summary>
    /// The machine's IOMMUs (#73, plan P1) and one lock around them and all domains. Once <see cref="Start"/> has turned one on, a device
    /// behind it reaches only the DMA memory of its own <see cref="DeviceGrant"/>. An IOMMU that stops answering stops the kernel: memory
    /// that a device may still write to could not be given to anybody.
    /// </summary>
    internal static unsafe class Iommus
    {
        private const int MaxIommus = 16;
        private const int MaxReserved = 32;
        private const ulong MaxReservedBytes = 4UL << 30;
        private const uint MaxDomains = 255;
        private const ulong PageBytes = 4096;

        // A device can go on for ever: so many different faults are reported, and so many in all are looked at.
        private const int MaxFaultLines = 32;
        private const int MaxFaults = 65536;

        private static SpinLock s_lock;
        private static IIommu[] s_iommus;
        private static int s_count;
        private static bool[] s_domains;            // which numbers are taken
        private static DmaDomain[] s_reserved;      // of devices that go on using memory from the firmware's time
        private static int s_reservedCount;
        private static int s_faults;
        private static int s_faultLines;
        private static IommuFault s_lastFault;

        /// <summary>How many work; without one, a device reaches all memory.</summary>
        public static int Count => s_count;

        /// <summary>Once the interrupt controller works and before any process runs.</summary>
        [KernelAllocates]
        public static void Start()
        {
            s_iommus = new IIommu[MaxIommus];
            s_domains = new bool[MaxDomains + 1];
            for (var i = 0; HalIommu.TryStart(InterruptStartup.Platform, i, out var iommu, out var problem); i++)
            {
                if (iommu == null || s_count == MaxIommus)
                {
                    KernelLog.Write("warning: iommu ");
                    KernelLog.WriteDecimal((ulong)i);
                    KernelLog.Write(" cannot be used: ");
                    KernelLog.WriteLine(iommu == null ? problem : "there are too many");
                    continue;
                }

                s_iommus[s_count++] = iommu;
                KernelLog.Write("iommu: ");
                KernelLog.Write(iommu.Name);
                KernelLog.WriteLine(", a device reaches only its driver's DMA memory");
                if (iommu.TryGetFaultLine(out var line) && (InterruptDispatcher.IsRegistered(line.Number) || InterruptDispatcher.TryRegister(line, &OnFault)))
                    iommu.ReportFaults();
                else
                    KernelLog.WriteLine("iommu: refused accesses are not reported");
            }

            if (s_count == 0)
                KernelLog.WriteLine("warning: no IOMMU: a device can reach all memory, so only its driver's signature protects it");
            else
                OpenReservations();
        }

        // The firmware's word is taken for which device it is, but not for memory that is anybody's: only for what the memory map keeps from use.
        [KernelAllocates]
        private static void OpenReservations()
        {
            s_reserved = new DmaDomain[MaxReserved];
            for (var i = 0; HalIommu.TryGetReservation(InterruptStartup.Platform, i, out var requesterId, out var first, out var last); i++)
            {
                var bytes = last + 1 - first;
                if (last < first || bytes > MaxReservedBytes || !HardwareRegistry.IsKeptFromUse(first, bytes) || !TryReserve(requesterId, first, bytes))
                {
                    KernelLog.Write("warning: iommu: memory that the firmware reserved stays closed to device ");
                    WriteDevice(requesterId);
                    KernelLog.WriteLine();
                }
            }
        }

        [KernelAllocates]
        private static bool TryReserve(uint requesterId, ulong first, ulong bytes)
        {
            var domain = FindReserved(requesterId);
            if (domain == null)
            {
                domain = s_reservedCount == MaxReserved ? null : TryCreateDomain(requesterId, out _);
                if (domain == null)
                    return false;
                s_reserved[s_reservedCount++] = domain;
            }

            // Ranges may overlap, so page by page.
            for (ulong at = 0; at < bytes; at += PageBytes)
            {
                if (!TryOpenForGood(domain, first + at, isRegisters: false))
                    return false;
            }

            KernelLog.Write("iommu: device ");
            WriteDevice(requesterId);
            KernelLog.Write(" keeps ");
            KernelLog.WriteSize(bytes);
            KernelLog.Write(" that the firmware reserved at ");
            KernelLog.WriteHex(first, 16);
            KernelLog.WriteLine();
            return true;
        }

        private static DmaDomain FindReserved(uint requesterId)
        {
            for (var i = 0; i < s_reservedCount; i++)
            {
                if (s_reserved[i].RequesterId == requesterId)
                    return s_reserved[i];
            }

            return null;
        }

        /// <summary>For the device with <paramref name="requesterId"/>; null when it is behind no IOMMU or there are too many domains.</summary>
        [KernelAllocates]
        public static DmaDomain TryCreateDomain(uint requesterId, out bool isConfined)
        {
            // Its driver's memory comes on top, and goes again.
            var reserved = FindReserved(requesterId);
            isConfined = reserved != null;
            if (isConfined)
                return reserved;
            var state = SpinLock.Acquire(ref s_lock);
            IIommu iommu = null;
            for (var i = 0; i < s_count && iommu == null; i++)
                iommu = s_iommus[i].Covers(requesterId) ? s_iommus[i] : null;
            isConfined = iommu != null;
            uint number = 0;
            for (uint i = 1; iommu != null && number == 0 && i <= MaxDomains && i <= iommu.LastDomain; i++)
                number = s_domains[i] ? 0 : i;
            if (number != 0)
                s_domains[number] = true;
            SpinLock.Release(ref s_lock, state);
            return number == 0 ? null
                : new DmaDomain(iommu, requesterId, number, new PageTableMemory(PhysicalMemory.DirectMapOffset, &AllocateFrame, &FreeFrame));
        }

        public static bool TryOpen(DmaDomain domain, PhysAddr first, ulong count)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var isOpen = domain.TryOpen(first, count, out var isAnswering);
            SpinLock.Release(ref s_lock, state);
            Require(isAnswering);
            return isOpen;
        }

        public static bool TryOpenForMsis(DmaDomain domain, ulong address) =>
            !domain.TranslatesMsis || TryOpenForGood(domain, address & ~(PageBytes - 1), isRegisters: true);

        private static bool TryOpenForGood(DmaDomain domain, ulong page, bool isRegisters)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var isOpen = domain.TryOpenForGood(new PhysAddr(page), isRegisters, out var isAnswering);
            SpinLock.Release(ref s_lock, state);
            Require(isAnswering);
            return isOpen;
        }

        public static void Close(DmaDomain domain, PhysAddr first, ulong count)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var isAnswering = domain.TryClose(first, count);
            SpinLock.Release(ref s_lock, state);
            Require(isAnswering);
        }

        public static void End(DmaDomain domain)
        {
            if (FindReserved(domain.RequesterId) != null)
                return;         // its driver's memory is closed already, page by page
            var state = SpinLock.Acquire(ref s_lock);
            var isAnswering = domain.TryEnd();
            s_domains[domain.Number] = !isAnswering;
            SpinLock.Release(ref s_lock, state);
            Require(isAnswering);
            Kernel.Free(domain);
        }

        /// <summary>
        /// After the machine slept (#109), before any driver may use its device: until then none has been told that it may write to memory. All of them
        /// have to work again.
        /// </summary>
        public static void Restore()
        {
            var isAnswering = true;
            var state = SpinLock.Acquire(ref s_lock);
            for (var i = 0; i < s_count; i++)
                isAnswering &= s_iommus[i].TryRestore();
            SpinLock.Release(ref s_lock, state);
            Require(isAnswering);
        }

        private static void Require(bool isAnswering)
        {
            if (!isAnswering)
                Panic.Now("the IOMMU does not answer");
        }

        // In interrupt context. Several may share the line, so each is asked.
        private static void OnFault(uint line)
        {
            for (var i = 0; i < s_count; i++)
            {
                while (true)
                {
                    var state = SpinLock.Acquire(ref s_lock);
                    var found = s_iommus[i].TryTakeFault(out var fault);
                    SpinLock.Release(ref s_lock, state);
                    if (!found)
                        break;
                    // One refused copy is many accesses.
                    if (s_faultLines == 0 || !fault.IsLike(s_lastFault))
                    {
                        s_faultLines++;
                        Report(fault);
                    }

                    s_lastFault = fault;
                    if (++s_faults < MaxFaults && s_faultLines < MaxFaultLines)
                        continue;
                    // The accesses are refused all the same, and a device cannot keep a CPU busy with them.
                    HalIrq.Disable(line);
                    KernelLog.WriteLine("iommu: no more refused accesses are reported");
                    return;
                }
            }
        }

        private static void Report(in IommuFault fault)
        {
            KernelLog.Write("iommu: device ");
            WriteDevice(fault.RequesterId);
            KernelLog.Write(!fault.HasAddress ? " was refused an access" : !fault.HasDirection ? " was refused an access at " : fault.IsWrite ? " was refused writing at " : " was refused reading at ");
            if (fault.HasAddress)
                KernelLog.WriteHex(fault.Address, 16);
            KernelLog.Write(" (cause ");
            KernelLog.WriteDecimal(fault.Cause);
            KernelLog.WriteLine(")");
        }

        private static void WriteDevice(uint requesterId)
        {
            WriteByte(requesterId >> 8);
            KernelLog.Write(":");
            WriteByte((requesterId >> 3) & 31);
            KernelLog.Write(".");
            KernelLog.WriteDecimal(requesterId & 7);
        }

        // Two hexadecimal digits, as PCI addresses are written everywhere.
        private static void WriteByte(uint value)
        {
            const string digits = "0123456789abcdef";
            var text = stackalloc byte[2];
            text[0] = (byte)digits[(int)(value >> 4) & 15];
            text[1] = (byte)digits[(int)value & 15];
            KernelLog.WriteAscii(text, 2);
        }

        // Empty in memory too, not only in the CPU's caches, before any table points at it.
        private static ulong AllocateFrame()
        {
            if (!PhysicalMemory.TryAllocate(out var frame))
                return 0;
            HalIommu.Clean(PhysicalMemory.DirectMapOffset + frame.Value, PageBytes);
            return frame.Value;
        }

        private static void FreeFrame(ulong frame) => PhysicalMemory.Free(new PhysAddr(frame));
    }
}
