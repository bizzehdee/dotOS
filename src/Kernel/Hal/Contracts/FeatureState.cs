namespace DotKernel.Hal.Contracts
{
    /// <summary>Whether the CPU has a feature, and whether the kernel turned it on.</summary>
    internal enum FeatureState
    {
        Absent,
        Present,
        Enabled,
    }
}
