namespace DotKernel.Core.Mm
{
    /// <summary>
    /// The shape of every kernel stack (docs/toolchain.md, "Threads and context switch"): 16 KiB in the upper
    /// half of a 32 KiB-aligned slot whose lower half is an unmapped guard. Inside a stack address bit 14 is
    /// 1 and in a guard 0, which is what the arm64 and riscv64 trap entries test (<c>StackSizeShift</c>)
    /// before saving anything. Thread stacks come from a window of such slots; the boot and emergency stacks
    /// in .bss have the same shape (Hal/Common/BootStack.S). Pure arithmetic, so the host tests compile it.
    /// </summary>
    internal static class KernelStackLayout
    {
        public const int SizeShift = 14;
        public const ulong StackBytes = 1UL << SizeShift;
        public const ulong SlotBytes = StackBytes * 2;

        // Below the heap's large-object window (KernelHeap), canonical in every page-table format.
        public const ulong WindowBase = 0xFFFF_FFFD_0000_0000;
        public const ulong WindowSize = 4UL * 1024 * 1024 * 1024;
        public const ulong SlotCount = WindowSize / SlotBytes;

        public static bool InWindow(ulong address) => address >= WindowBase && address - WindowBase < WindowSize;

        /// <summary>The lowest address of slot <paramref name="slot"/>'s stack (its guard lies below).</summary>
        public static ulong StackBase(ulong slot) => WindowBase + slot * SlotBytes + StackBytes;

        /// <summary>The slot whose stack starts at <paramref name="stackBase"/>, or false if none does.</summary>
        public static bool TrySlotOf(ulong stackBase, out ulong slot)
        {
            slot = 0;
            if (!InWindow(stackBase) || (stackBase - WindowBase) % SlotBytes != StackBytes)
                return false;
            slot = (stackBase - WindowBase) / SlotBytes;
            return true;
        }

        /// <summary>Whether <paramref name="address"/> lies in the guard of a slot in the window.</summary>
        public static bool IsWindowGuard(ulong address) => InWindow(address) && (address & StackBytes) == 0;

        /// <summary>
        /// The bounds of the window stack slot that holds <paramref name="address"/>, if it lies in a stack
        /// half; whether the stack is in use is the allocator's business.
        /// </summary>
        public static bool TryWindowStack(ulong address, out ulong low, out ulong high)
        {
            low = high = 0;
            if (!InWindow(address) || (address & StackBytes) == 0)
                return false;
            low = (address & ~(SlotBytes - 1)) + StackBytes;
            high = low + StackBytes;
            return true;
        }
    }
}
