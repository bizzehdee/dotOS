using DotKernel.Core.Debug;
using DotKernel.Core.Sync;
using DotKernel.Hal;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Mm
{
    /// <summary>
    /// Kernel stacks for threads (#23): each a 16 KiB stack mapped read-write and never executable, above a
    /// 16 KiB guard that stays unmapped (<see cref="KernelStackLayout"/>). Also answers which stack holds an
    /// address, for backtraces and the overflow report: the boot stack, the emergency stack, or a window slot.
    /// </summary>
    internal static unsafe class KernelStacks
    {
        public const ulong StackBytes = KernelStackLayout.StackBytes;
        private const ulong PageBytes = 4096;
        private const ulong PagesPerStack = StackBytes / PageBytes;

        private static SpinLock s_lock;
        private static FrameBitmap s_slots;
        private static bool s_ready;
        private static ulong s_bootLow;
        private static ulong s_bootHigh;
        private static ulong s_emergencyLow;
        private static ulong s_emergencyHigh;

        public static ulong InUse { get; private set; }

        /// <summary>The boot and emergency stacks; called before anything can fault, so backtraces know them.</summary>
        public static void Describe(ImageLayout* layout)
        {
            s_bootLow = layout->BootStackBase;
            s_bootHigh = layout->BootStackTop;
            s_emergencyLow = layout->EmergencyStackBase;
            s_emergencyHigh = layout->EmergencyStackTop;
        }

        /// <summary>After the heap: the slot bitmap comes from contiguous frames.</summary>
        public static void Initialise()
        {
            if (HalContext.StackSizeShift != KernelStackLayout.SizeShift)
                Panic.Now("the trap entry's stack check and the kernel disagree on the stack size");

            var bitmapFrames = (FrameBitmap.WordsFor(KernelStackLayout.SlotCount) * 8 + PageBytes - 1) / PageBytes;
            var bitmap = PhysicalMemory.AllocateContiguous(bitmapFrames, 1);
            s_slots = new FrameBitmap(PhysicalMemory.Map(bitmap), KernelStackLayout.SlotCount);
            s_slots.MarkFree(0, KernelStackLayout.SlotCount);
            s_ready = true;
        }

        /// <summary>A zeroed, mapped stack; returns its lowest address (the top is that plus <see cref="StackBytes"/>).</summary>
        public static ulong Allocate()
        {
            if (!s_ready)
                Panic.Now("kernel stack allocated before KernelStacks.Initialise");

            var state = SpinLock.Acquire(ref s_lock);
            if (!s_slots.TryAllocate(out var slot))
                Panic.Now("kernel stack window full");
            InUse++;
            SpinLock.Release(ref s_lock, state);

            var stackBase = KernelStackLayout.StackBase(slot);
            for (ulong i = 0; i < PagesPerStack; i++)
            {
                var result = KernelAddressSpace.Map(new VirtAddr(stackBase + i * PageBytes), PhysicalMemory.Allocate(), PageFlags.Read | PageFlags.Write);
                if (result != MapResult.Mapped)
                    Panic.Now("could not map a kernel stack");
            }

            return stackBase;
        }

        /// <summary>
        /// Unmaps and frees a stack from <see cref="Allocate"/>, once no CPU's TLB holds it. Never the stack the
        /// caller runs on, and with no lock held (the shootdown waits for other CPUs).
        /// </summary>
        public static void Free(ulong stackBase)
        {
            if (!KernelStackLayout.TrySlotOf(stackBase, out var slot) || s_slots.IsFree(slot))
                Panic.Now("freed a kernel stack that was not allocated");

            var frames = stackalloc PhysAddr[(int)PagesPerStack];
            KernelAddressSpace.Unmap(new VirtAddr(stackBase), PagesPerStack, frames);
            for (ulong i = 0; i < PagesPerStack; i++)
                PhysicalMemory.Free(frames[i]);

            var state = SpinLock.Acquire(ref s_lock);
            s_slots.Free(slot);
            InUse--;
            SpinLock.Release(ref s_lock, state);
        }

        /// <summary>Whether <paramref name="address"/> is in the guard below a kernel stack.</summary>
        public static bool IsGuard(ulong address) =>
            KernelStackLayout.IsWindowGuard(address)
            || (address >= s_bootLow - StackBytes && address < s_bootLow)
            || (address >= s_emergencyLow - StackBytes && address < s_emergencyLow);

        /// <summary>The stack holding <paramref name="address"/>, for walking it; empty if none does.</summary>
        public static StackRange Containing(ulong address)
        {
            if (address >= s_bootLow && address < s_bootHigh)
                return new StackRange(s_bootLow, s_bootHigh);
            if (address >= s_emergencyLow && address < s_emergencyHigh)
                return new StackRange(s_emergencyLow, s_emergencyHigh);
            if (KernelStackLayout.TryWindowStack(address, out var low, out var high))
                return new StackRange(low, high);
            return default;
        }
    }
}
