using DotKernel.Core;
using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.Arm64
{
    /// <summary>Finds the machine's IOMMUs (#73): SMMUv3s in the ACPI table <c>IORT</c>.</summary>
    internal sealed unsafe class Arm64Iommu : IHalIommu
    {
        private const ulong ToDevice = 1;

        private Arm64Iommu()
        {
        }

        [KernelAllocates]
        public static bool TryStart(PlatformAccess* platform, int index, out IIommu iommu, out string problem)
        {
            iommu = null;
            problem = string.Empty;
            if (!platform->HasAcpi || !platform->Acpi.TryFind(Iort.Signature, out var table, out var length))
            {
                if (index != 0 || !platform->HasDeviceTree || !platform->DeviceTree.TryFindCompatible("arm,smmu-v3", out _, out _, out _))
                    return false;
                problem = "it is in a device tree, which is not supported";
                return true;
            }

            if (!Iort.TryRead(table, length, out var iort))
            {
                problem = "its ACPI table is damaged";
                return index == 0;
            }

            if (!iort.TryGetSmmu(index, out var node, out var registers, out var line, out var isCoherent))
                return false;
            if (registers == 0 || registers % 4096 != 0 || registers >= 1UL << 48)
                problem = "its registers are nowhere";
            else
                iommu = SmmuIommu.TryStart(platform, platform->MapDevice(new PhysAddr(registers), SmmuIommu.RegisterBytes).Value, iort, node, line, isCoherent, out problem);
            return true;
        }

        public static bool TryGetReservation(PlatformAccess* platform, int index, out uint requesterId, out ulong first, out ulong last)
        {
            requesterId = 0;
            first = 1;
            last = 0;
            return platform->HasAcpi && platform->Acpi.TryFind(Iort.Signature, out var table, out var length)
                && Iort.TryRead(table, length, out var iort) && iort.TryGetReservation(index, out requesterId, out first, out last);
        }

        public static void Clean(ulong address, ulong bytes) => Arm64Cpu.SyncDma(address, bytes, ToDevice);
    }
}
