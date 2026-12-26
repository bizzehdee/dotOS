using DotKernel.Core;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.DeviceTree;

namespace DotKernel.Hal.RiscV64
{
    /// <summary>
    /// Finds the machine's IOMMUs in the device tree (#73): nodes that are <c>riscv,iommu</c>, for the devices that the PCI host's
    /// <c>iommu-map</c> gives them.
    /// </summary>
    internal sealed unsafe class RiscV64Iommu : IHalIommu
    {
        private RiscV64Iommu()
        {
        }

        [KernelAllocates]
        public static bool TryStart(PlatformAccess* platform, int index, out IIommu iommu, out string problem)
        {
            iommu = null;
            problem = string.Empty;
            if (!platform->HasDeviceTree)
                return false;
            var tree = platform->DeviceTree;
            if (!tree.TryFindCompatible("riscv,iommu", index, out var node, out var addressCells, out var sizeCells))
            {
                if (index != 0 || !tree.TryFindCompatible("riscv,pci-iommu", out _, out _, out _))
                    return false;
                problem = "it is a PCI device, which is not supported";
                return true;
            }

            if (!tree.TryReadReg(node, 0, addressCells, sizeCells, out var address, out var size) || size < RiscVIommu.RegisterBytes
                || !tree.TryReadCell(node, "phandle", 0, out var phandle)
                || !tree.TryReadCell(node, "#iommu-cells", 0, out var cells) || cells != 1)
            {
                problem = "its device tree node is damaged";
                return true;
            }

            if (!tree.TryFindCompatible("pci-host-ecam-generic", out var host, out _, out _) || !tree.TryGetProperty(host, "iommu-map", out var map, out var length))
            {
                problem = "no PCI host names it";
                return true;
            }

            if (!tree.TryReadCell(node, "interrupts", 0, out var line))
                line = 0;
            iommu = RiscVIommu.TryStart(platform, platform->MapDevice(new PhysAddr(address), size).Value, new IdMap(map, length), phandle, line, out problem);
            return true;
        }

        public static bool TryGetReservation(PlatformAccess* platform, int index, out uint requesterId, out ulong first, out ulong last)
        {
            requesterId = 0;
            first = 1;
            last = 0;
            return false;
        }

        // DMA is coherent here, as it is for drivers (RiscV64Cpu.SyncDma).
        public static void Clean(ulong address, ulong bytes)
        {
        }
    }
}
