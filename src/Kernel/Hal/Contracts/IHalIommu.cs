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

        /// <summary>
        /// The <paramref name="index"/>th range of memory that the firmware had a device use and that the device must go on reaching, such as
        /// the graphics unit's; false past the last. One without meaning has a <paramref name="last"/> byte before its <paramref name="first"/>.
        /// </summary>
        static abstract bool TryGetReservation(PlatformAccess* platform, int index, out uint requesterId, out ulong first, out ulong last);

        /// <summary>Puts what the CPU wrote where an IOMMU that does not look in its caches reads it.</summary>
        static abstract void Clean(ulong address, ulong bytes);
    }
}
