using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;

namespace DotKernel.Hal.RiscV64
{
    // RISC-V Sv39 and Sv48 page-table entries (privileged spec, "Supervisor-Level ISA", virtual memory
    // sections). Both formats share every entry; they differ in levels and in the canonical address
    // range. A and D are set by the kernel, so no fault arises where the hardware does not set them
    // (Svade). Memory keeps the platform's attributes (PBMT 0); cache modes arrive with M2 #14.
    // Pure: compiled into the kernel and into tests/Host.
    internal static class SvEntry
    {
        public const ulong Valid = 1UL << 0;
        public const ulong Readable = 1UL << 1;
        public const ulong Writable = 1UL << 2;
        public const ulong Executable = 1UL << 3;
        public const ulong UserAccessible = 1UL << 4;
        public const ulong GlobalMapping = 1UL << 5;
        public const ulong Accessed = 1UL << 6;
        public const ulong Dirty = 1UL << 7;

        private const int PpnShift = 10;
        private const ulong PpnMask = (1UL << 44) - 1;

        public static bool IsLeaf(ulong entry, int level) => level == 0 || (entry & (Readable | Executable)) != 0;

        public static ulong Address(ulong entry) => ((entry >> PpnShift) & PpnMask) << 12;

        public static ulong EncodeTable(ulong table) => ((table >> 12) << PpnShift) | Valid;

        public static ulong EncodeLeaf(ulong physical, PageFlags flags)
        {
            var entry = ((physical >> 12) << PpnShift) | Valid | Accessed;
            var write = (flags & PageFlags.Write) != 0;
            if (write || (flags & PageFlags.Read) != 0)
                entry |= Readable;                  // W without R is reserved
            if (write)
                entry |= Writable | Dirty;
            if ((flags & PageFlags.Execute) != 0)
                entry |= Executable;
            if ((flags & PageFlags.User) != 0)
                entry |= UserAccessible;
            if ((flags & PageFlags.Global) != 0)
                entry |= GlobalMapping;
            return entry;
        }

        public static PageFlags DecodeFlags(ulong entry)
        {
            var flags = PageFlags.None;
            if ((entry & Readable) != 0)
                flags |= PageFlags.Read;
            if ((entry & Writable) != 0)
                flags |= PageFlags.Write;
            if ((entry & Executable) != 0)
                flags |= PageFlags.Execute;
            if ((entry & UserAccessible) != 0)
                flags |= PageFlags.User;
            if ((entry & GlobalMapping) != 0)
                flags |= PageFlags.Global;
            return flags;
        }

        // Bits 63 down to addressBits - 1 all equal.
        public static bool IsCanonical(ulong virtualAddress, int addressBits)
        {
            var upper = virtualAddress >> (addressBits - 1);
            return upper == 0 || upper == ~0UL >> (addressBits - 1);
        }
    }

    internal readonly struct Sv39PageTableFormat : IPageTableFormat
    {
        public static int Levels => 3;

        public static bool IsCanonical(ulong virtualAddress) => SvEntry.IsCanonical(virtualAddress, 39);

        public static bool IsValid(ulong entry) => (entry & SvEntry.Valid) != 0;

        public static bool IsLeaf(ulong entry, int level) => SvEntry.IsLeaf(entry, level);

        public static bool CanHoldLeaf(int level) => level <= 2;

        public static ulong Address(ulong entry, int level) => SvEntry.Address(entry);

        public static ulong EncodeTable(ulong table) => SvEntry.EncodeTable(table);

        public static ulong EncodeLeaf(ulong physical, PageFlags flags, int level) => SvEntry.EncodeLeaf(physical, flags);

        public static PageFlags DecodeFlags(ulong entry) => SvEntry.DecodeFlags(entry);
    }

    internal readonly struct Sv48PageTableFormat : IPageTableFormat
    {
        public static int Levels => 4;

        public static bool IsCanonical(ulong virtualAddress) => SvEntry.IsCanonical(virtualAddress, 48);

        public static bool IsValid(ulong entry) => (entry & SvEntry.Valid) != 0;

        public static bool IsLeaf(ulong entry, int level) => SvEntry.IsLeaf(entry, level);

        public static bool CanHoldLeaf(int level) => level <= 2;

        public static ulong Address(ulong entry, int level) => SvEntry.Address(entry);

        public static ulong EncodeTable(ulong table) => SvEntry.EncodeTable(table);

        public static ulong EncodeLeaf(ulong physical, PageFlags flags, int level) => SvEntry.EncodeLeaf(physical, flags);

        public static PageFlags DecodeFlags(ulong entry) => SvEntry.DecodeFlags(entry);
    }
}
