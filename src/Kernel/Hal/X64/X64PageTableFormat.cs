using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;

namespace DotKernel.Hal.X64
{
    // x86-64 4-level paging entries (Intel SDM Vol. 3A, "4-Level Paging and 5-Level Paging"; AMD APM
    // Vol. 2, "Long-Mode Page Translation"). Leaves use PAT entry 0 (write-back, as Limine programs
    // it); cache modes arrive with M2 #14. Pure: compiled into the kernel and into tests/Host.
    internal readonly struct X64PageTableFormat : IPageTableFormat
    {
        public const ulong Present = 1UL << 0;
        public const ulong Writable = 1UL << 1;
        public const ulong UserAccessible = 1UL << 2;
        public const ulong Accessed = 1UL << 5;
        public const ulong Dirty = 1UL << 6;
        public const ulong LargePage = 1UL << 7;
        public const ulong GlobalPage = 1UL << 8;
        public const ulong NoExecute = 1UL << 63;

        // Bits 51:12 of a table or 4 KiB page; a large leaf's address starts at bit 21 or 30, and its
        // bit 12 is the PAT bit.
        private const ulong AddressMask = 0x000F_FFFF_FFFF_F000;

        // 1 GiB leaves need CPUID 0x80000001 EDX bit 26 (Page1GB); X64Mmu sets this at boot.
        public static bool GigabytePages { get; set; }

        public static int Levels => 4;

        // 48-bit addresses: bits 63:47 all equal.
        public static bool IsCanonical(ulong virtualAddress)
        {
            var upper = virtualAddress >> 47;
            return upper == 0 || upper == 0x1FFFF;
        }

        public static bool IsValid(ulong entry) => (entry & Present) != 0;

        public static bool IsLeaf(ulong entry, int level) =>
            level == 0 || (level <= 2 && (entry & LargePage) != 0);

        public static bool CanHoldLeaf(int level) => level <= 1 || (level == 2 && GigabytePages);

        public static ulong Address(ulong entry, int level)
        {
            if (level == 0 || (entry & LargePage) == 0)
                return entry & AddressMask;
            var lowBits = (1UL << (12 + 9 * level)) - 1;
            return entry & AddressMask & ~lowBits;
        }

        // Intermediate tables allow everything; each leaf decides.
        public static ulong EncodeTable(ulong table) => table | Present | Writable | UserAccessible;

        public static ulong EncodeLeaf(ulong physical, PageFlags flags, int level)
        {
            var entry = physical | Present | Accessed;
            if ((flags & PageFlags.Write) != 0)
                entry |= Writable | Dirty;
            if ((flags & PageFlags.User) != 0)
                entry |= UserAccessible;
            if ((flags & PageFlags.Global) != 0)
                entry |= GlobalPage;
            if ((flags & PageFlags.Execute) == 0)
                entry |= NoExecute;
            if (level > 0)
                entry |= LargePage;
            return entry;
        }

        public static PageFlags DecodeFlags(ulong entry)
        {
            var flags = PageFlags.Read;
            if ((entry & Writable) != 0)
                flags |= PageFlags.Write;
            if ((entry & NoExecute) == 0)
                flags |= PageFlags.Execute;
            if ((entry & UserAccessible) != 0)
                flags |= PageFlags.User;
            if ((entry & GlobalPage) != 0)
                flags |= PageFlags.Global;
            return flags;
        }
    }
}
