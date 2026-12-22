using System.Threading;
using DotKernel.Core.Smp;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Mm
{
    /// <summary>
    /// One access to a physical address the kernel keeps no mapping of (#63), on behalf of firmware's code. Registers are
    /// mapped uncached at a page of this CPU's own for that access alone, with interrupts masked, so no other CPU ever uses the
    /// mapping. An address nothing answers at gives false: the fault ends the access and nothing else (<see cref="TryAbandon"/>).
    /// </summary>
    internal static unsafe class PhysicalAccess
    {
        private const ulong PageBytes = 4096;

        private const int Idle = 0;
        private const int UnderWay = 1;
        private const int Faulted = 2;

        private static Progress s_progress;

        /// <summary>Must succeed once before <see cref="TryAccess"/>.</summary>
        public static bool TryPrepare()
        {
            // A page after the CPUs' keeps their page table in use. Were it freed when the only access ends, another CPU could
            // still walk it.
            if (!PhysicalMemory.TryAllocate(out var frame))
                return false;
            if (KernelAddressSpace.Map(PageOf(IHalSmp.MaxCpus), frame, PageFlags.Read) == MapResult.Mapped)
                return true;
            PhysicalMemory.Free(frame);
            return false;
        }

        /// <summary>
        /// Reads or writes <paramref name="bytes"/> (1, 2, 4 or 8, naturally aligned) at <paramref name="physical"/>.
        /// <paramref name="isDevice"/>: registers; otherwise memory in the direct map, reached there so that its caching stays the same.
        /// </summary>
        public static bool TryAccess(ulong physical, int bytes, bool write, bool isDevice, ref ulong value)
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            bool ok;
            if (!isDevice)
            {
                ok = TryAccess((ulong)PhysicalMemory.Map(new PhysAddr(physical)), bytes, write, ref value);
            }
            else
            {
                var page = PageOf((int)HalCpu.CpuLocal->Index);
                var frame = new PhysAddr(physical & ~(PageBytes - 1));
                ok = KernelAddressSpace.Map(page, frame, PageFlags.Read | PageFlags.Write | PageFlags.CacheDevice) == MapResult.Mapped;
                if (ok)
                {
                    HalMmu.InvalidateLocal(page);
                    ok = TryAccess(page.Value + physical % PageBytes, bytes, write, ref value);
                    KernelAddressSpace.UnmapOwn(page);
                }
            }

            HalCpu.RestoreInterrupts(state);
            return ok;
        }

        /// <summary>
        /// For the trap dispatcher, on a trap from kernel mode: when it is this CPU's access that faulted, ends that access, which
        /// then gives false. The kernel's own register accesses, by the same stubs, are not under way here and still panic.
        /// </summary>
        public static bool TryAbandon(TrapFrame* frame)
        {
            if (!Cpus.Ready)
                return false;
            fixed (Progress* progress = &s_progress)
            {
                var own = progress->PerCpu + HalCpu.CpuLocal->Index;
                if (HalCpu.LoadAcquire(ref *own) != UnderWay || !HalTrap.TryLeaveDeviceAccess(frame))
                    return false;
                Volatile.Write(ref *own, Faulted);
                return true;
            }
        }

        // With interrupts masked, so that this CPU does nothing else meanwhile.
        private static bool TryAccess(ulong address, int bytes, bool write, ref ulong value)
        {
            fixed (Progress* progress = &s_progress)
            {
                var own = progress->PerCpu + HalCpu.CpuLocal->Index;
                Volatile.Write(ref *own, UnderWay);
                ulong read = 0;
                if (write)
                    HalCpu.WriteDevice(address, bytes, value);
                else
                    read = HalCpu.ReadDevice(address, bytes);
                var ok = HalCpu.LoadAcquire(ref *own) == UnderWay;
                Volatile.Write(ref *own, Idle);
                if (ok && !write)
                    value = read;
                return ok;
            }
        }

        private static VirtAddr PageOf(int cpu) => new(KernelAddressSpace.OwnPagesBase + (ulong)cpu * PageBytes);

        private struct Progress
        {
            public fixed int PerCpu[IHalSmp.MaxCpus];
        }
    }
}
