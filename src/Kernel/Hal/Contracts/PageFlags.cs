namespace DotKernel.Hal.Contracts
{
    // What a mapping allows, in portable terms (plan §3.1). Each architecture's page-table format
    // turns these into its own bits; Read is implied by any valid mapping on x64 and arm64.
    [System.Flags]
    internal enum PageFlags : uint
    {
        None = 0,
        Read = 1 << 0,
        Write = 1 << 1,
        Execute = 1 << 2,
        User = 1 << 3,
        Global = 1 << 4,
    }
}
