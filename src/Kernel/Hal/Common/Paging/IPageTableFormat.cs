using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.Paging
{
    // One architecture's page-table entry format, for PageTableEditor. Every format the kernel uses has a
    // 4 KiB granule and 512 eight-byte entries per table, so a level's index is the 9 bits above
    // 12 + 9 x level, with level 0 holding 4 KiB pages, level 1 2 MiB leaves and level 2 1 GiB leaves.
    internal interface IPageTableFormat
    {
        // Table levels, root included: 4 for x64, arm64 and Sv48, 3 for Sv39.
        static abstract int Levels { get; }

        // Whether va is a valid address in this format's address space (sign-extended for x64 and
        // RISC-V; arm64 TTBR1 addresses are the top 48 bits set).
        static abstract bool IsCanonical(ulong virtualAddress);

        static abstract bool IsValid(ulong entry);

        // Whether a valid entry at level maps memory instead of pointing at the next table.
        static abstract bool IsLeaf(ulong entry, int level);

        static abstract bool CanHoldLeaf(int level);

        // The physical address an entry at level points at: the next table, or the start of the leaf's
        // memory. The level matters on x64, where bit 12 of a large leaf is the PAT bit.
        static abstract ulong Address(ulong entry, int level);

        // Of an entry at level; AMD's IOMMU wants to know the level in it.
        static abstract ulong EncodeTable(ulong table, int level);

        static abstract ulong EncodeLeaf(ulong physical, PageFlags flags, int level);

        // A leaf's flags. The level matters on x64, where bit 7 is a 4 KiB leaf's PAT bit and a large
        // leaf's page-size bit.
        static abstract PageFlags DecodeFlags(ulong entry, int level);
    }
}
