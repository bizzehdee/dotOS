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
        private const uint MaxDomains = 255;

        // A device can go on for ever: so many different faults are reported, and so many in all are looked at.
        private const int MaxFaultLines = 32;
        private const int MaxFaults = 65536;

        private static SpinLock s_lock;
        private static IIommu[] s_iommus;
        private static int s_count;
        private static bool[] s_domains;            // which numbers are taken
        private static int s_faults;
        private static int s_faultLines;
        private static IommuFault s_lastFault;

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
                if (!iommu.TryGetFaultLine(out var line) || !(InterruptDispatcher.IsRegistered(line.Number) || InterruptDispatcher.TryRegister(line, &OnFault)))
                    KernelLog.WriteLine("iommu: refused accesses are not reported");
            }

            if (s_count == 0)
                KernelLog.WriteLine("warning: no IOMMU: a device can reach all memory, so only its driver's signature protects it");
        }

        /// <summary>For the device with <paramref name="requesterId"/>; null when it is behind no IOMMU or there are too many domains.</summary>
        [KernelAllocates]
        public static DmaDomain TryCreateDomain(uint requesterId, out bool isConfined)
        {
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

        public static bool TryOpenForMsis(DmaDomain domain, ulong address)
        {
            if (!domain.TranslatesMsis)
                return true;
            var state = SpinLock.Acquire(ref s_lock);
            var isOpen = domain.TryOpenForGood(new PhysAddr(address & ~0xFFFUL), out var isAnswering);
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
            var state = SpinLock.Acquire(ref s_lock);
            var isAnswering = domain.TryEnd();
            s_domains[domain.Number] = !isAnswering;
            SpinLock.Release(ref s_lock, state);
            Require(isAnswering);
            Kernel.Free(domain);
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
            WriteByte(fault.RequesterId >> 8);
            KernelLog.Write(":");
            WriteByte((fault.RequesterId >> 3) & 31);
            KernelLog.Write(".");
            KernelLog.WriteDecimal(fault.RequesterId & 7);
            KernelLog.Write(fault.IsWrite ? " was refused writing at " : " was refused reading at ");
            KernelLog.WriteHex(fault.Address, 16);
            KernelLog.Write(" (cause ");
            KernelLog.WriteDecimal(fault.Cause);
            KernelLog.WriteLine(")");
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

        private static ulong AllocateFrame() => PhysicalMemory.TryAllocate(out var frame) ? frame.Value : 0;

        private static void FreeFrame(ulong frame) => PhysicalMemory.Free(new PhysAddr(frame));
    }
}
