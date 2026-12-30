using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;

namespace DotKernel.Hal.X64
{
    /// <summary>
    /// What Intel's VT-d reads and writes in memory (#73; specification revision 5.20, chapters 6 and 9), in legacy mode: root and context
    /// entries, invalidation descriptors of 128 bits, and fault records. Pure: tested on the host.
    /// </summary>
    internal static class VtdFormat
    {
        public const ulong Present = 1;

        private const ulong TypeContexts = 1;
        private const ulong TypeTranslations = 2;
        private const ulong TypeWait = 5;
        private const ulong All = 1UL << 4;
        private const ulong OneDomain = 2UL << 4;
        private const ulong OneDevice = 3UL << 4;
        private const ulong Drain = 3UL << 6;           // reads and writes that are under way
        private const ulong WriteStatus = 1UL << 5;
        private const int DomainShift = 16;
        private const int SourceShift = 32;

        /// <summary>A context's second word.</summary>
        /// <param name="levels">Of the page tables: 3 or 4.</param>
        public static ulong ContextHigh(uint domain, int levels) => (uint)(levels - 2) | ((ulong)domain << 8);

        public static uint DomainOf(ulong contextHigh) => (uint)(contextHigh >> 8) & 0xFFFF;

        public static ulong InvalidateContext(uint device, uint domain) =>
            TypeContexts | OneDevice | ((ulong)domain << DomainShift) | ((ulong)(device & 0xFFFF) << SourceShift);

        public static ulong InvalidateAllContexts => TypeContexts | All;

        public static ulong InvalidateDomain(uint domain) => TypeTranslations | OneDomain | Drain | ((ulong)domain << DomainShift);

        public static ulong InvalidateAllDomains => TypeTranslations | All | Drain;

        /// <summary>Done when all before it is: <paramref name="value"/> is then written to the address in the second word.</summary>
        public static ulong Wait(uint value) => TypeWait | WriteStatus | ((ulong)value << 32);

        /// <summary>The second word of a fault record; false when nothing is recorded in it.</summary>
        public static bool TryReadFault(ulong high, out uint device, out uint reason, out bool isWrite)
        {
            const ulong fault = 1UL << 63;
            const ulong read = 1UL << 62;
            device = (uint)high & 0xFFFF;
            reason = (uint)(high >> 32) & 0xFF;
            isWrite = (high & read) == 0;
            return (high & fault) != 0;
        }
    }

    /// <summary>Second-stage entries (section 9.8): read 0, write 1, address 51:12. One that allows neither is not there.</summary>
    internal static class VtdEntry
    {
        private const ulong Allowed = 3;
        private const ulong AddressMask = 0x000F_FFFF_FFFF_F000;

        public static bool IsValid(ulong entry) => (entry & Allowed) != 0;

        public static ulong Address(ulong entry) => entry & AddressMask;

        // Every level has to allow an access, so a table allows all.
        public static ulong Encode(ulong physical) => physical | Allowed;
    }

    /// <summary>Four levels: addresses of 48 bits.</summary>
    internal readonly struct Vtd48PageTableFormat : IPageTableFormat
    {
        public static int Levels => 4;

        public static bool IsCanonical(ulong virtualAddress) => virtualAddress >> 48 == 0;

        public static bool IsValid(ulong entry) => VtdEntry.IsValid(entry);

        public static bool IsLeaf(ulong entry, int level) => level == 0;

        public static bool CanHoldLeaf(int level) => level == 0;

        public static ulong Address(ulong entry, int level) => VtdEntry.Address(entry);

        public static ulong EncodeTable(ulong table, int level) => VtdEntry.Encode(table);

        public static ulong EncodeLeaf(ulong physical, PageFlags flags, int level) => VtdEntry.Encode(physical);

        public static PageFlags DecodeFlags(ulong entry, int level) => PageFlags.Read | PageFlags.Write;
    }

    /// <summary>Three levels: addresses of 39 bits.</summary>
    internal readonly struct Vtd39PageTableFormat : IPageTableFormat
    {
        public static int Levels => 3;

        public static bool IsCanonical(ulong virtualAddress) => virtualAddress >> 39 == 0;

        public static bool IsValid(ulong entry) => VtdEntry.IsValid(entry);

        public static bool IsLeaf(ulong entry, int level) => level == 0;

        public static bool CanHoldLeaf(int level) => level == 0;

        public static ulong Address(ulong entry, int level) => VtdEntry.Address(entry);

        public static ulong EncodeTable(ulong table, int level) => VtdEntry.Encode(table);

        public static ulong EncodeLeaf(ulong physical, PageFlags flags, int level) => VtdEntry.Encode(physical);

        public static PageFlags DecodeFlags(ulong entry, int level) => PageFlags.Read | PageFlags.Write;
    }
}
