namespace DotKernel.Hal.Contracts
{
    // What IHalMmu.Unmap did.
    internal enum UnmapResult
    {
        Unmapped,
        NotMapped,
        SizeMismatch,
    }
}
