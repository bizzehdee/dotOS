#nullable disable
using DotKernel.Core.Mm;

namespace DotKernel.Core.Caps
{
    /// <summary>
    /// What each thing a process causes costs its memory quota (#38), in bytes. Kernel objects are charged a fixed size
    /// above what they occupy in the heap, so slab rounding is covered; the kernel's reserve (QuotaPolicy) absorbs the
    /// rest. Page-table frames are charged exactly as they are allocated (Mm/TableCharge).
    /// </summary>
    internal static class Charges
    {
        public const ulong PageBytes = 4096;

        /// <summary>An endpoint, a notification, a memory object's header: each well under this in the heap.</summary>
        public const ulong SmallObject = 256;

        /// <summary>A thread: its object (with its log line of some 550 bytes), scheduler entity and kernel stack with its guard page.</summary>
        public const ulong Thread = 1536 + SmallObject + KernelStackLayout.StackBytes + PageBytes;

        /// <summary>A process: its object, address space object and root table frame, and its first capability table arrays.</summary>
        public const ulong Process = 3 * SmallObject + PageBytes + 1024;

        /// <summary>A memory object of <paramref name="pages"/>: its frames, their array and its header.</summary>
        public static ulong MemoryObject(ulong pages) => pages * PageBytes + pages * 8 + SmallObject;
    }
}
