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

                    *slot = TFormat.EncodeTable(created, current);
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

                // A kernel table directly under the root stays: user roots copy the kernel's top-level entries
                // (x64, riscv64; #29), so those must never change once user roots exist.
                if (tableLevel + 1 == TFormat.Levels - 1 && IsKernelHalf(virtualAddress))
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

        /// <summary>
        /// Creates a table under every empty top-level entry of the kernel half (indices 256-511), so that the
        /// entries user roots copy (<see cref="CopyKernelHalf"/>) never change. False when frames ran out.
        /// </summary>
        public static bool FillKernelHalf(in PageTableMemory memory, PhysAddr root)
        {
            var table = memory.Table(root.Value);
            for (var i = EntriesPerTable / 2; i < EntriesPerTable; i++)
            {
                if (TFormat.IsValid(table[i]))
                    continue;
                var created = memory.AllocateZeroedFrame();
                if (created == 0)
                    return false;
                table[i] = TFormat.EncodeTable(created, TFormat.Levels - 1);
            }

            return true;
        }

        /// <summary>Copies the kernel half of <paramref name="kernelRoot"/>'s top-level entries into <paramref name="userRoot"/>.</summary>
        public static void CopyKernelHalf(in PageTableMemory memory, PhysAddr kernelRoot, PhysAddr userRoot)
        {
            var from = memory.Table(kernelRoot.Value);
            var to = memory.Table(userRoot.Value);
            for (var i = EntriesPerTable / 2; i < EntriesPerTable; i++)
                to[i] = from[i];
        }

        /// <summary>
        /// Takes apart the user half of a user root: the first <paramref name="userEntries"/> top-level entries.
        /// Calls <paramref name="freeLeaf"/> with each leaf's physical address and size in bytes, frees every
        /// table below the root and clears the entries. The root itself is the caller's to free.
        /// </summary>
        public static void DestroyUserHalf(in PageTableMemory memory, PhysAddr root, int userEntries, delegate*<ulong, ulong, void> freeLeaf)
        {
            var table = memory.Table(root.Value);
            var top = TFormat.Levels - 1;
            for (var i = 0; i < userEntries && i < EntriesPerTable; i++)
            {
                var entry = table[i];
                if (!TFormat.IsValid(entry))
                    continue;
                table[i] = 0;
                if (TFormat.IsLeaf(entry, top))
                    freeLeaf(TFormat.Address(entry, top), 1UL << (PageShift + IndexBits * top));
                else
                    DestroyTable(memory, TFormat.Address(entry, top), top - 1, freeLeaf);
            }
        }

        private static void DestroyTable(in PageTableMemory memory, ulong table, int level, delegate*<ulong, ulong, void> freeLeaf)
        {
            var entries = memory.Table(table);
            for (var i = 0; i < EntriesPerTable; i++)
            {
                var entry = entries[i];
                if (!TFormat.IsValid(entry))
                    continue;
                entries[i] = 0;
                if (level == 0 || TFormat.IsLeaf(entry, level))
                    freeLeaf(TFormat.Address(entry, level), 1UL << (PageShift + IndexBits * level));
                else
                    DestroyTable(memory, TFormat.Address(entry, level), level - 1, freeLeaf);
            }

            memory.FreeFrame(table);
        }

        // Kernel addresses are the upper half on every architecture: bit 63 set.
        private static bool IsKernelHalf(ulong virtualAddress) => (virtualAddress >> 63) != 0;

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
