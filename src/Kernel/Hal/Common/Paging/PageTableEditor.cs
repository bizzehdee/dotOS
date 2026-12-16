using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.Paging
{
    // Maps, unmaps and translates in page tables of any format (IPageTableFormat), through the direct
    // map. No mapping is ever both writable and executable (W^X, plan P1): Map refuses one, whoever asks. The walk is the same on every architecture; only entries differ, so the walk is written once.
    // Missing tables are created on the way down; a mapping never replaces another, and a large leaf
    // in the way is refused rather than split. Unmap frees every table it leaves empty, so mapping and
    // unmapping returns every frame. Pure: compiled into the kernel and into tests/Host.
    internal static unsafe class PageTableEditor<TFormat>
        where TFormat : IPageTableFormat
    {
        private const int PageShift = 12;
        private const int IndexBits = 9;
        private const ulong IndexMask = (1UL << IndexBits) - 1;
        private const int EntriesPerTable = 512;

        public static bool TryCreateRoot(in PageTableMemory memory, out PhysAddr root)
        {
            var frame = memory.AllocateZeroedFrame();
            root = new PhysAddr(frame);
            return frame != 0;
        }

        public static MapResult Map(in PageTableMemory memory, PhysAddr root, VirtAddr virtualAddress, PhysAddr physical, PageFlags flags, PageSize size)
        {
            if ((flags & (PageFlags.Write | PageFlags.Execute)) == (PageFlags.Write | PageFlags.Execute))
                return MapResult.WriteAndExecute;
            var level = LeafLevel(size);
            if (level >= TFormat.Levels || !TFormat.CanHoldLeaf(level))
                return MapResult.SizeUnsupported;
            var pageBytes = 1UL << (PageShift + IndexBits * level);
            if ((virtualAddress.Value & (pageBytes - 1)) != 0 || (physical.Value & (pageBytes - 1)) != 0)
                return MapResult.Misaligned;
            if (!TFormat.IsCanonical(virtualAddress.Value))
                return MapResult.NotCanonical;

            // Tables created by this call, remembered by the first one, so a failure can undo them.
            ulong* firstCreatedSlot = null;
            ulong firstCreatedTable = 0;
            var firstCreatedLevel = 0;

            var table = root.Value;
            for (var current = TFormat.Levels - 1; current > level; current--)
            {
                var slot = memory.Table(table) + Index(virtualAddress.Value, current);
                var entry = *slot;
                if (!TFormat.IsValid(entry))
                {
                    var created = memory.AllocateZeroedFrame();
                    if (created == 0)
                    {
                        Undo(memory, firstCreatedSlot, firstCreatedTable, firstCreatedLevel, virtualAddress.Value);
                        return MapResult.OutOfTableMemory;
                    }

                    *slot = TFormat.EncodeTable(created);
                    if (firstCreatedSlot == null)
                    {
                        firstCreatedSlot = slot;
                        firstCreatedTable = created;
                        firstCreatedLevel = current - 1;
                    }

                    table = created;
                    continue;
                }

                if (TFormat.IsLeaf(entry, current))
                    return MapResult.AlreadyMapped;
                table = TFormat.Address(entry, current);
            }

            var leafSlot = memory.Table(table) + Index(virtualAddress.Value, level);
            if (TFormat.IsValid(*leafSlot))
                return MapResult.AlreadyMapped;
            *leafSlot = TFormat.EncodeLeaf(physical.Value, flags, level);
            return MapResult.Mapped;
        }

        public static UnmapResult Unmap(in PageTableMemory memory, PhysAddr root, VirtAddr virtualAddress, PageSize size)
        {
            var level = LeafLevel(size);
            if (level >= TFormat.Levels || !TFormat.IsCanonical(virtualAddress.Value))
                return UnmapResult.NotMapped;

            var table = root.Value;
            for (var current = TFormat.Levels - 1; current >= level; current--)
            {
                var slot = memory.Table(table) + Index(virtualAddress.Value, current);
                var entry = *slot;
                if (!TFormat.IsValid(entry))
                    return UnmapResult.NotMapped;

                var isLeaf = current == 0 || TFormat.IsLeaf(entry, current);
                if (current > level)
                {
                    if (isLeaf)
                        return UnmapResult.SizeMismatch;    // a larger page covers the address
                    table = TFormat.Address(entry, current);
                    continue;
                }

                if (!isLeaf)
                    return UnmapResult.SizeMismatch;        // a table, not a page of this size
                if ((virtualAddress.Value & ((1UL << (PageShift + IndexBits * level)) - 1)) != 0)
                    return UnmapResult.SizeMismatch;
                *slot = 0;
                FreeEmptyTables(memory, root, virtualAddress.Value, level);
                return UnmapResult.Unmapped;
            }

            return UnmapResult.NotMapped;
        }

        public static bool Translate(in PageTableMemory memory, PhysAddr root, VirtAddr virtualAddress, out PhysAddr physical, out PageFlags flags, out PageSize size)
        {
            physical = default;
            flags = PageFlags.None;
            size = PageSize.Size4K;
            if (!TFormat.IsCanonical(virtualAddress.Value))
                return false;

            var table = root.Value;
            for (var current = TFormat.Levels - 1; current >= 0; current--)
            {
                var entry = memory.Table(table)[Index(virtualAddress.Value, current)];
                if (!TFormat.IsValid(entry))
                    return false;
                if (current == 0 || TFormat.IsLeaf(entry, current))
                {
                    if (current > 2)
                        return false;
                    var offsetMask = (1UL << (PageShift + IndexBits * current)) - 1;
                    physical = new PhysAddr(TFormat.Address(entry, current) + (virtualAddress.Value & offsetMask));
                    flags = TFormat.DecodeFlags(entry, current);
                    size = current == 0 ? PageSize.Size4K : current == 1 ? PageSize.Size2M : PageSize.Size1G;
                    return true;
                }

                table = TFormat.Address(entry, current);
            }

            return false;
        }

        // After a leaf at leafLevel was cleared: frees each table on the path, lowest first, while it is
        // empty. The root is never freed.
        private static void FreeEmptyTables(in PageTableMemory memory, PhysAddr root, ulong virtualAddress, int leafLevel)
        {
            for (var tableLevel = leafLevel; tableLevel < TFormat.Levels - 1; tableLevel++)
            {
                // Find the slot in the parent (at tableLevel + 1) that points at the table at tableLevel.
                var parent = root.Value;
                for (var current = TFormat.Levels - 1; current > tableLevel + 1; current--)
                    parent = TFormat.Address(memory.Table(parent)[Index(virtualAddress, current)], current);
                var parentSlot = memory.Table(parent) + Index(virtualAddress, tableLevel + 1);
                var table = TFormat.Address(*parentSlot, tableLevel + 1);
                if (!IsEmpty(memory.Table(table)))
                    return;
                *parentSlot = 0;
                memory.FreeFrame(table);
            }
        }

        // Frees the chain of tables a failed Map created: each holds the one entry leading down to the
        // next, at the index of the address being mapped.
        private static void Undo(in PageTableMemory memory, ulong* firstSlot, ulong firstTable, int firstLevel, ulong virtualAddress)
        {
            if (firstSlot == null)
                return;
            *firstSlot = 0;
            var table = firstTable;
            for (var level = firstLevel; ; level--)
            {
                var entry = memory.Table(table)[Index(virtualAddress, level)];
                memory.FreeFrame(table);
                if (level == 0 || !TFormat.IsValid(entry))
                    return;
                table = TFormat.Address(entry, level);
            }
        }

        private static bool IsEmpty(ulong* table)
        {
            for (var i = 0; i < EntriesPerTable; i++)
            {
                if (table[i] != 0)
                    return false;
            }

            return true;
        }

        private static ulong Index(ulong virtualAddress, int level) => (virtualAddress >> (PageShift + IndexBits * level)) & IndexMask;

        private static int LeafLevel(PageSize size) => size switch
        {
            PageSize.Size2M => 1,
            PageSize.Size1G => 2,
            _ => 0,
        };
    }
}
