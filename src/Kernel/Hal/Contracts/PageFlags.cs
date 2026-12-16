namespace DotKernel.Hal.Contracts
{
    // What a mapping allows, in portable terms (plan §3.1), and its cache mode. Each architecture's
    // page-table format turns these into its own bits; Read is implied by any valid mapping on x64 and
    // arm64. The cache mode is a two-bit field, not independent flags: write-back unless one is set.
    [System.Flags]
    internal enum PageFlags : uint
    {
        None = 0,
        Read = 1 << 0,
        Write = 1 << 1,
        Execute = 1 << 2,
        User = 1 << 3,
        Global = 1 << 4,

        // Normal cached memory: RAM.
        CacheWriteBack = 0 << 5,

        // Uncached, but writes may be gathered: framebuffers.
        CacheWriteCombining = 1 << 5,

        // Uncached normal memory.
        CacheUncached = 2 << 5,

        // Device registers: uncached, accesses neither gathered nor reordered, never executable.
        CacheDevice = 3 << 5,

        CacheModeMask = 3 << 5,
    }
}
