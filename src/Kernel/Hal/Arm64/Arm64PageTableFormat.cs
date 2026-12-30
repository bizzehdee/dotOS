using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;

namespace DotKernel.Hal.Arm64
{
    // VMSAv8-64 stage 1 descriptors with a 4 KiB granule and 4 levels, for the kernel's TTBR1 half
    // (Arm ARM D8.3, "Translation table descriptor formats", and D8.4, "Memory access control"). The
    // walker's level 0 is the architecture's level 3. Blocks are allowed at levels 1 and 2 (1 GiB,
    // 2 MiB). A leaf's cache mode is its AttrIndx into the MAIR Arm64Mmu programs: 0 Normal write-back,
    // 1 Normal non-cacheable (write-combining and uncached alike), 2 Device-nGnRnE. Device memory is
    // never executable. Pure: compiled into the kernel and into tests/Host.
    internal readonly struct Arm64PageTableFormat : IPageTableFormat
    {
        public const ulong Valid = 1UL << 0;
        public const ulong TableOrPage = 1UL << 1;
        public const ulong AttrIndexShift = 2;          // AttrIndx[2:0], bits 4:2
        public const ulong AttrIndexMask = 7UL << 2;
        public const ulong AttrNormalWriteBack = 0;
        public const ulong AttrNormalNonCacheable = 1;
        public const ulong AttrDevice = 2;
        public const ulong ApUser = 1UL << 6;           // AP[1]: EL0 access
        public const ulong ApReadOnly = 1UL << 7;       // AP[2]
        public const ulong InnerShareable = 3UL << 8;   // SH[1:0] = 0b11
        public const ulong AccessFlag = 1UL << 10;
        public const ulong NotGlobal = 1UL << 11;
        public const ulong PrivilegedExecuteNever = 1UL << 53;
        public const ulong UnprivilegedExecuteNever = 1UL << 54;

        // Output address bits 47:12.
        private const ulong AddressMask = 0x0000_FFFF_FFFF_F000;

        public static int Levels => 4;

        // With T0SZ = T1SZ = 16: TTBR1 (kernel) addresses have the top 16 bits all set, TTBR0 (user, #29)
        // addresses all clear. Which root a walk starts from decides the half; the indices are the same.
        public static bool IsCanonical(ulong virtualAddress) => virtualAddress >> 48 == 0xFFFF || virtualAddress >> 48 == 0;

        public static bool IsValid(ulong entry) => (entry & Valid) != 0;

        // At level 3 (walker level 0) 0b11 is a page; at levels 1 and 2, 0b01 is a block and 0b11 a table.
        public static bool IsLeaf(ulong entry, int level) =>
            level == 0 || (level <= 2 && (entry & TableOrPage) == 0);

        public static bool CanHoldLeaf(int level) => level <= 2;

        public static ulong Address(ulong entry, int level) => entry & AddressMask;

        public static ulong EncodeTable(ulong table, int level) => table | Valid | TableOrPage;

        public static ulong EncodeLeaf(ulong physical, PageFlags flags, int level)
        {
            var entry = physical | Valid | InnerShareable | AccessFlag;
            if (level == 0)
                entry |= TableOrPage;
            if ((flags & PageFlags.Write) == 0)
                entry |= ApReadOnly;
            var user = (flags & PageFlags.User) != 0;
            if (user)
                entry |= ApUser;
            if ((flags & PageFlags.Global) == 0)
                entry |= NotGlobal;

            var mode = flags & PageFlags.CacheModeMask;
            var attribute = mode switch
            {
                PageFlags.CacheWriteCombining or PageFlags.CacheUncached => AttrNormalNonCacheable,
                PageFlags.CacheDevice => AttrDevice,
                _ => AttrNormalWriteBack,
            };
            entry |= attribute << (int)AttrIndexShift;

            // The kernel never executes user memory; user code never executes kernel memory; nothing
            // executes device memory.
            var execute = (flags & PageFlags.Execute) != 0 && mode != PageFlags.CacheDevice;
            if (user || !execute)
                entry |= PrivilegedExecuteNever;
            if (!user || !execute)
                entry |= UnprivilegedExecuteNever;
            return entry;
        }

        public static PageFlags DecodeFlags(ulong entry, int level)
        {
            var flags = PageFlags.Read;
            if ((entry & ApReadOnly) == 0)
                flags |= PageFlags.Write;
            var user = (entry & ApUser) != 0;
            if (user)
                flags |= PageFlags.User;
            if ((entry & (user ? UnprivilegedExecuteNever : PrivilegedExecuteNever)) == 0)
                flags |= PageFlags.Execute;
            if ((entry & NotGlobal) == 0)
                flags |= PageFlags.Global;
            var attribute = (entry & AttrIndexMask) >> (int)AttrIndexShift;
            return flags | attribute switch
            {
                AttrNormalWriteBack => PageFlags.CacheWriteBack,
                AttrNormalNonCacheable => PageFlags.CacheWriteCombining,
                AttrDevice => PageFlags.CacheDevice,
                _ => PageFlags.CacheUncached,
            };
        }
    }
}
