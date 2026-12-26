using System.Threading;
using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.Paging
{
    /// <summary>
    /// An IOMMU's page tables (#73): 4 KiB pages, each under its own address, to read and write. An IOMMU may read memory without looking in
    /// the CPU's caches, so each entry that changed is given to <c>clean</c> (address, bytes), unless that is null; a new table is clean when
    /// it comes from <see cref="PageTableMemory.AllocateZeroedFrame"/>. Pure: compiled into the kernel and tests/Host.
    /// </summary>
    internal static unsafe class IdentityTables<TFormat>
        where TFormat : IPageTableFormat
    {
        private const int EntriesPerTable = 512;

        /// <param name="limit">The first address that is too high for the tables or the IOMMU.</param>
        public static MapResult Map(in PageTableMemory memory, PhysAddr root, PhysAddr page, ulong limit, delegate*<ulong, ulong, void> clean,
            PageFlags cacheMode = PageFlags.CacheWriteBack)
        {
            // What an IOMMU sees of a request without more said is an access in user mode.
            const PageFlags flags = PageFlags.Read | PageFlags.Write | PageFlags.User;
            if (page.Value >= limit)
                return MapResult.NotCanonical;
            var result = PageTableEditor<TFormat>.Map(memory, root, new VirtAddr(page.Value), page, flags | cacheMode, PageSize.Size4K);
            CleanPath(memory, root, page, clean);
            return result;
        }

        public static void Unmap(in PageTableMemory memory, PhysAddr root, PhysAddr page, delegate*<ulong, ulong, void> clean)
        {
            PageTableEditor<TFormat>.Unmap(memory, root, new VirtAddr(page.Value), PageSize.Size4K);
            CleanPath(memory, root, page, clean);
        }

        /// <summary>Frees every table; the memory they opened is its owner's to free.</summary>
        public static void Destroy(in PageTableMemory memory, PhysAddr root)
        {
            PageTableEditor<TFormat>.DestroyUserHalf(memory, root, EntriesPerTable, &Keep);
            memory.FreeFrame(root.Value);
        }

        // Every entry on the way to the page, up to the first that leads nowhere: one of them is what changed.
        private static void CleanPath(in PageTableMemory memory, PhysAddr root, PhysAddr page, delegate*<ulong, ulong, void> clean)
        {
            Interlocked.MemoryBarrier();
            if (clean == null)
                return;
            var table = root.Value;
            for (var level = TFormat.Levels - 1; level >= 0; level--)
            {
                var entry = memory.Table(table) + ((page.Value >> (12 + 9 * level)) & (EntriesPerTable - 1));
                clean((ulong)entry, sizeof(ulong));
                if (!TFormat.IsValid(*entry))
                    return;
                table = TFormat.Address(*entry, level);
            }
        }

        private static void Keep(ulong physical, ulong bytes)
        {
        }
    }
}
