using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    /// <summary>Finds the machine's IOMMUs (#73): none yet.</summary>
    internal sealed unsafe class X64Iommu : IHalIommu
    {
        private X64Iommu()
        {
        }

        public static bool TryStart(PlatformAccess* platform, int index, out IIommu iommu, out string problem)
        {
            iommu = null;
            problem = string.Empty;
            return false;
        }
    }
}
