namespace DotKernel.Hal.Contracts
{
    /// <summary>What a faulting memory access tried to do.</summary>
    internal enum MemoryAccess
    {
        Read,
        Write,
        Execute,
    }
}
