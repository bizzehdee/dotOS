using DotKernel.Abi;

namespace DotKernel.User.Runtime
{
    /// <summary>
    /// The page-level heap (#42): runs of fresh, zeroed, read-write pages, each its own memory object mapped into the
    /// runtime's window of the user half (<see cref="UserLayout.RuntimeWindowLow"/>), where the kernel places nothing. The
    /// window's first address is random. Address bookkeeping is <see cref="AddressRanges"/>, the live allocations
    /// <see cref="AllocationTable"/>; both live in pages this heap maps for itself. Freeing closes the memory object,
    /// which unmaps the pages and has the kernel zero them. Thread-safe.
    /// </summary>
    internal static unsafe class PageHeap
    {
        public const ulong PageBytes = AddressRanges.PageBytes;

        /// <summary>The most pages one memory object can have (the kernel's MemCreate limit, docs/toolchain.md).</summary>
        public const ulong MaxPages = 65536;

        private const Rights ReadWrite = Rights.Read | Rights.Write;

        private static Lock s_lock;
        private static AddressRanges s_ranges;
        private static AllocationTable s_table;
        private static Block s_rangesBlock;
        private static Block s_tableBlock;

        /// <summary>The runtime window's bounds, and the random first address within it.</summary>
        public static ulong WindowLow { get; private set; }

        public static ulong WindowHigh { get; private set; }

        public static ulong Base { get; private set; }

        /// <summary>
        /// Sets up the heap for a user half of 2^<paramref name="addressBits"/> bytes, starting at a random page in the
        /// lower half of the runtime window. False when the bookkeeping pages cannot be mapped.
        /// </summary>
        public static bool Initialise(int addressBits, ulong random)
        {
            WindowLow = UserLayout.RuntimeWindowLow(addressBits);
            WindowHigh = UserLayout.RuntimeWindowHigh(addressBits);
            var places = (WindowHigh - WindowLow) / 2 / PageBytes;
            Base = WindowLow + random % places * PageBytes;
            s_ranges.Initialise(Base, WindowHigh, null, 0);
            if (!MapBlock(1, out s_rangesBlock))
                return false;
            s_ranges.MoveStorage((PageRange*)s_rangesBlock.Address, Capacity(s_rangesBlock, sizeof(PageRange)));
            if (!MapBlock(1, out s_tableBlock))
                return false;
            s_table.Initialise((PageAllocation*)s_tableBlock.Address, Capacity(s_tableBlock, sizeof(PageAllocation)));
            return true;
        }

        /// <summary>
        /// The address of <paramref name="pages"/> fresh zeroed pages, with <paramref name="guardPages"/> unmapped pages
        /// reserved below them; 0 when the window, the quota or the kernel's per-object limit refuses.
        /// </summary>
        public static ulong Allocate(ulong pages, ulong guardPages = 0)
        {
            if (pages == 0 || pages > MaxPages || guardPages > MaxPages)
                return 0;
            s_lock.Enter();
            ulong address = 0;
            if (EnsureRoom() && MapBlock(pages, out var block, guardPages))
            {
                s_table.Add(new PageAllocation { Address = block.Address, Pages = pages, GuardPages = guardPages, Handle = block.Handle });
                address = block.Address;
            }

            s_lock.Exit();
            return address;
        }

        /// <summary>
        /// Takes <paramref name="pages"/> pages of the window's addresses without mapping anything there (#48): for a caller
        /// that maps memory objects of its own into them. 0 when the window has no room. Give them back with
        /// <see cref="Unreserve"/>, once nothing is mapped there.
        /// </summary>
        public static ulong Reserve(ulong pages)
        {
            if (pages == 0)
                return 0;
            s_lock.Enter();
            var address = EnsureRoom() ? s_ranges.Take(pages) : 0;
            s_lock.Exit();
            return address;
        }

        /// <summary>Gives back addresses <see cref="Reserve"/> took. False when the free list could not grow to hold them.</summary>
        public static bool Unreserve(ulong address, ulong pages)
        {
            s_lock.Enter();
            var given = EnsureRoom() && s_ranges.Give(address, pages);
            s_lock.Exit();
            return given;
        }

        /// <summary>Frees what <see cref="Allocate"/> returned at <paramref name="address"/>; false for any other address.</summary>
        public static bool Free(ulong address) => Release(address, close: true);

        /// <summary>
        /// Forgets the allocation at <paramref name="address"/> without closing its memory object, which its owner has
        /// already closed (a finished thread closes its own stack); its handle may name something else by now.
        /// </summary>
        public static bool Forget(ulong address) => Release(address, close: false);

        /// <summary>The memory object behind the allocation at <paramref name="address"/>, or 0.</summary>
        public static ulong HandleOf(ulong address)
        {
            s_lock.Enter();
            var index = s_table.Find(address);
            var handle = index < 0 ? 0 : s_table.At(index).Handle;
            s_lock.Exit();
            return handle;
        }

        /// <summary>Whether <paramref name="address"/> lies in pages this heap has handed out and not yet freed.</summary>
        public static bool Holds(ulong address)
        {
            s_lock.Enter();
            var held = s_table.FindContaining(address) >= 0;
            s_lock.Exit();
            return held;
        }

        /// <summary>How many allocations are live, for tests.</summary>
        public static int Count => s_table.Count;

        private static bool Release(ulong address, bool close)
        {
            s_lock.Enter();
            var index = s_table.Find(address);
            var released = index >= 0 && EnsureRoom();
            if (released)
            {
                var allocation = s_table.RemoveAt(index);
                if (close)
                    Syscalls.CapClose(allocation.Handle);
                s_ranges.Give(allocation.Address - allocation.GuardPages * PageBytes, allocation.Pages + allocation.GuardPages);
            }

            s_lock.Exit();
            return released;
        }

        // Grows either list that is full, so the next Add or Give has an entry. Under the lock.
        private static bool EnsureRoom() => (!s_ranges.IsFull || GrowRanges()) && (!s_table.IsFull || GrowTable());

        private static bool GrowRanges()
        {
            if (!MapBlock(s_rangesBlock.Pages * 2, out var bigger))
                return false;
            s_ranges.MoveStorage((PageRange*)bigger.Address, Capacity(bigger, sizeof(PageRange)));
            UnmapBlock(s_rangesBlock);
            s_rangesBlock = bigger;
            return true;
        }

        private static bool GrowTable()
        {
            if (!MapBlock(s_tableBlock.Pages * 2, out var bigger))
                return false;
            s_table.MoveStorage((PageAllocation*)bigger.Address, Capacity(bigger, sizeof(PageAllocation)));
            UnmapBlock(s_tableBlock);
            s_tableBlock = bigger;
            return true;
        }

        // Takes the address range and maps a fresh object of `pages` pages above `guardPages` unmapped ones. Giving a
        // range back never needs an entry here: the lists were grown first, or the range lies at the frontier.
        private static bool MapBlock(ulong pages, out Block block, ulong guardPages = 0)
        {
            block = default;
            var range = s_ranges.Take(pages + guardPages);
            if (range == 0)
                return false;
            var address = range + guardPages * PageBytes;
            if (Syscalls.MemCreate(pages, out var handle) != Status.Ok)
            {
                s_ranges.Give(range, pages + guardPages);
                return false;
            }

            if (Syscalls.MemMap(handle, address, ReadWrite) != Status.Ok)
            {
                Syscalls.CapClose(handle);
                s_ranges.Give(range, pages + guardPages);
                return false;
            }

            block = new Block { Address = address, Pages = pages, Handle = handle };
            return true;
        }

        private static void UnmapBlock(Block block)
        {
            Syscalls.CapClose(block.Handle);
            s_ranges.Give(block.Address, block.Pages);
        }

        private static int Capacity(Block block, int entryBytes) => (int)(block.Pages * PageBytes / (ulong)entryBytes);

        private struct Block
        {
            public ulong Address;
            public ulong Pages;
            public ulong Handle;
        }
    }
}
