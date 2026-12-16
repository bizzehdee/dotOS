namespace DotKernel.Hal.Contracts
{
    // The page sizes every architecture's 4 KiB-granule format can map: a 4 KiB page, or a 2 MiB or
    // 1 GiB leaf one or two levels up (plan §3.2).
    internal enum PageSize
    {
        Size4K,
        Size2M,
        Size1G,
    }
}
