namespace DotKernel.Hal.Contracts
{
    /// <summary>Where the platform's IOMMUs are (#73).</summary>
    internal unsafe interface IHalIommu
    {
        /// <summary>
        /// Finds the <paramref name="index"/>th IOMMU that the firmware's tables name and turns it on, so that no device behind it reaches
        /// memory; false past the last. <paramref name="iommu"/> is null when it cannot be used, for the reason in <paramref name="problem"/>;
        /// what is behind it then goes on as if it was not there.
        /// </summary>
        static abstract bool TryStart(PlatformAccess* platform, int index, out IIommu iommu, out string problem);
    }
}
