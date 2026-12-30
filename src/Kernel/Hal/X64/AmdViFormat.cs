using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;

namespace DotKernel.Hal.X64
{
    /// <summary>
    /// What AMD's IOMMU reads and writes in memory (#73; specification 48882 revision 3.05, sections 2.2, 2.4 and 2.5): device table entries,
    /// commands of 128 bits, and event records. Pure: tested on the host.
    /// </summary>
    internal static class AmdViFormat
    {
        public const int EntryWords = 4;                // of 64 bits, for each device

        private const ulong Valid = 1;
        private const ulong TranslationValid = 1UL << 1;
        private const ulong FourLevels = 4UL << 9;
        private const ulong Readable = 1UL << 61;
        private const ulong Writable = 1UL << 62;
        private const int SystemManagementShift = 40;   // bits 105:104, in the second word

        private const ulong WaitCommand = 1UL << 60;
        private const ulong InvalidateEntryCommand = 2UL << 60;
        private const ulong InvalidatePagesCommand = 3UL << 60;
        private const ulong WaitStores = 1;
        private const ulong WaitFlushes = 1UL << 2;
        private const ulong AllPages = 0x7FFF_FFFF_FFFF_F003;   // every address, and the directories

        private const uint IllegalEntry = 1;
        private const uint PageFault = 2;
        private const uint TableReadFailed = 3;
        private const uint PageTableReadFailed = 4;
        private const uint InvalidRequest = 8;

        /// <summary>
        /// The first word of a device that reaches nothing: its entry is valid, and has no translation (Table 44). An entry with a translation
        /// that allows nothing would do as well, but QEMU 10.2.1 lets such a device reach everything.
        /// </summary>
        public static ulong Refused => Valid;

        /// <summary>The first word of a device that goes through the page tables at <paramref name="root"/>.</summary>
        public static ulong Through(ulong root) => Valid | TranslationValid | FourLevels | Readable | Writable | root;

        /// <summary>The second word. All else in it is off: exclusion, port I/O, and addresses that a device translated itself.</summary>
        /// <param name="settings">The firmware's, of which only the messages of system management count here.</param>
        public static ulong Domain(uint domain, byte settings) => domain | ((ulong)(settings >> 4 & 3) << SystemManagementShift);

        public static uint DomainOf(ulong second) => (uint)second & 0xFFFF;

        /// <summary>Done when all before it is: the second word is then written to <paramref name="address"/>.</summary>
        public static ulong Wait(ulong address) => WaitCommand | address | WaitFlushes | WaitStores;

        public static ulong InvalidateEntry(uint device) => InvalidateEntryCommand | (device & 0xFFFF);

        /// <summary>The first word; <see cref="InvalidatePagesSecond"/> is the other.</summary>
        public static ulong InvalidatePages(uint domain) => InvalidatePagesCommand | ((ulong)domain << 32);

        public static ulong InvalidatePagesSecond => AllPages;

        /// <summary>Entries and pages of all; only where the features say so.</summary>
        public static ulong InvalidateAll => 8UL << 60;

        /// <summary>A record of the event log; false for one that is not about an access of a device.</summary>
        public static bool TryReadEvent(ulong first, ulong address, out IommuFault fault)
        {
            const ulong isPresent = 1UL << 52;
            const ulong isWrite = 1UL << 53;
            var code = (uint)(first >> 60);
            var device = (uint)first & 0xFFFF;
            // Whether it was a write is said only of a page that is there.
            fault = code != PageFault ? new IommuFault(device, code)
                : (first & isPresent) == 0 ? new IommuFault(device, address, code)
                : new IommuFault(device, address, (first & isWrite) != 0, code);
            return code is IllegalEntry or PageFault or TableReadFailed or PageTableReadFailed or InvalidRequest;
        }
    }

    /// <summary>
    /// The IOMMU's page tables with four levels: addresses of 48 bits (section 2.2.3). Present 0, the level of the next table 11:9, address
    /// 51:12, read 61, write 62.
    /// </summary>
    internal readonly struct AmdViPageTableFormat : IPageTableFormat
    {
        private const ulong Present = 1;
        private const ulong Allowed = 3UL << 61;
        private const ulong AddressMask = 0x000F_FFFF_FFFF_F000;
        private const int LevelShift = 9;

        public static int Levels => 4;

        public static bool IsCanonical(ulong virtualAddress) => virtualAddress >> 48 == 0;

        public static bool IsValid(ulong entry) => (entry & Present) != 0;

        public static bool IsLeaf(ulong entry, int level) => level == 0;

        public static bool CanHoldLeaf(int level) => level == 0;

        public static ulong Address(ulong entry, int level) => entry & AddressMask;

        // Every level has to allow an access, so a table allows all. The specification counts levels from 1: the table below is `level`.
        public static ulong EncodeTable(ulong table, int level) => table | Allowed | ((ulong)level << LevelShift) | Present;

        public static ulong EncodeLeaf(ulong physical, PageFlags flags, int level) => physical | Allowed | Present;

        public static PageFlags DecodeFlags(ulong entry, int level) => PageFlags.Read | PageFlags.Write;
    }
}
