using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.Arm64
{
    /// <summary>Finds the machine's IOMMUs (#73): none yet.</summary>
    internal sealed unsafe class Arm64Iommu : IHalIommu
    {
        private Arm64Iommu()
        {
        }

        public static bool TryStart(PlatformAccess* platform, int index, out IIommu iommu, out string problem)
        {
            iommu = null;
            problem = string.Empty;
            return false;
        }

        public static bool TryGetReservation(PlatformAccess* platform, int index, out uint requesterId, out ulong first, out ulong last)
        {
            requesterId = 0;
            first = 1;
            last = 0;
            return false;
        }

        public static void Clean(ulong address, ulong bytes)
        {
        }
    }
}
