using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;

namespace DotKernel.Hal.X64
{
    // x86-64 4-level paging entries (Intel SDM Vol. 3A, "4-Level Paging and 5-Level Paging"; AMD APM
    // Vol. 2, "Long-Mode Page Translation"). A leaf's cache mode is a PAT index, PAT:PCD:PWT, against
    // the layout X64Mmu programs: 0 WB, 3 UC, 5 WC (Intel SDM Vol. 3A, "Page Attribute Table").
    // Pure: compiled into the kernel and into tests/Host.
    internal readonly struct X64PageTableFormat : IPageTableFormat
    {
        public const ulong Present = 1UL << 0;
        public const ulong Writable = 1UL << 1;
        public const ulong UserAccessible = 1UL << 2;
        public const ulong WriteThrough = 1UL << 3;     // PWT
        public const ulong CacheDisable = 1UL << 4;     // PCD
        public const ulong Accessed = 1UL << 5;
        public const ulong Dirty = 1UL << 6;
        public const ulong LargePage = 1UL << 7;
        public const ulong GlobalPage = 1UL << 8;
        public const ulong NoExecute = 1UL << 63;
        public const ulong PatSmall = 1UL << 7;         // PAT bit of a 4 KiB leaf
        public const ulong PatLarge = 1UL << 12;        // PAT bit of a 2 MiB or 1 GiB leaf

        // Without PAT the CPU has no write-combining type, and WC maps to UC; X64Mmu sets this at boot.
        public static bool PageAttributeTable { get; set; } = true;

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
        public static ulong EncodeTable(ulong table, int level) => table | Present | Writable | UserAccessible;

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

            var patBit = level == 0 ? PatSmall : PatLarge;
            switch (flags & PageFlags.CacheModeMask)
            {
                case PageFlags.CacheWriteCombining when PageAttributeTable:
                    entry |= patBit | WriteThrough;             // PAT index 5: WC
                    break;
                case PageFlags.CacheWriteCombining:
                case PageFlags.CacheUncached:
                case PageFlags.CacheDevice:
                    entry |= CacheDisable | WriteThrough;       // PAT index 3: UC
                    break;
            }

            return entry;
        }

        public static PageFlags DecodeFlags(ulong entry, int level)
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
            return flags | CacheMode(entry, level);
        }

        // A large leaf keeps its PAT bit at 12, where a 4 KiB leaf has it at 7; bit 7 of a large leaf is
        // PS, so only the level tells them apart. Index 3 (UC) decodes as Device, the mode MMIO asks for.
        private static PageFlags CacheMode(ulong entry, int level)
        {
            var pat = level == 0 ? (entry & PatSmall) != 0 : (entry & PatLarge) != 0;
            var index = (pat ? 4 : 0) | ((entry & CacheDisable) != 0 ? 2 : 0) | ((entry & WriteThrough) != 0 ? 1 : 0);
            return index switch
            {
                0 => PageFlags.CacheWriteBack,
                5 => PageFlags.CacheWriteCombining,
                3 => PageFlags.CacheDevice,
                _ => PageFlags.CacheUncached,
            };
        }
    }
}
