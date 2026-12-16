using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;

namespace DotKernel.Hal.Arm64
{
    // VMSAv8-64 stage 1 descriptors with a 4 KiB granule and 4 levels, for the kernel's TTBR1 half
    // (Arm ARM D8.3, "Translation table descriptor formats", and D8.4, "Memory access control"). The
    // walker's level 0 is the architecture's level 3. Blocks are allowed at levels 1 and 2 (1 GiB,
    // 2 MiB). Memory uses MAIR attribute 0, Normal write-back (Limine's; cache modes arrive with M2 #14),
    // inner shareable. Pure: compiled into the kernel and into tests/Host.
    internal readonly struct Arm64PageTableFormat : IPageTableFormat
    {
        public const ulong Valid = 1UL << 0;
        public const ulong TableOrPage = 1UL << 1;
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

        // TTBR1 addresses with T1SZ = 16: the top 16 bits all set. The lower (TTBR0) half arrives with
        // user address spaces in M6.
        public static bool IsCanonical(ulong virtualAddress) => virtualAddress >> 48 == 0xFFFF;

        public static bool IsValid(ulong entry) => (entry & Valid) != 0;

        // At level 3 (walker level 0) 0b11 is a page; at levels 1 and 2, 0b01 is a block and 0b11 a table.
        public static bool IsLeaf(ulong entry, int level) =>
            level == 0 || (level <= 2 && (entry & TableOrPage) == 0);

        public static bool CanHoldLeaf(int level) => level <= 2;

        public static ulong Address(ulong entry, int level) => entry & AddressMask;

        public static ulong EncodeTable(ulong table) => table | Valid | TableOrPage;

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

            // The kernel never executes user memory; user code never executes kernel memory.
            var execute = (flags & PageFlags.Execute) != 0;
            if (user || !execute)
                entry |= PrivilegedExecuteNever;
            if (!user || !execute)
                entry |= UnprivilegedExecuteNever;
            return entry;
        }

        public static PageFlags DecodeFlags(ulong entry)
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
            return flags;
        }
    }
}
