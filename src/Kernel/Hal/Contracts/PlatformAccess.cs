using DotKernel.Hal.Acpi;

namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// What the HAL needs from the kernel to find and reach the platform's interrupt controllers, timers
    /// and UART: the firmware's ACPI tables (when it has them), the direct map, and device mappings
    /// through a managed function pointer, so the HAL stays independent of the core
    /// (as <see cref="PageTableMemory"/> does).
    /// </summary>
    internal readonly unsafe struct PlatformAccess
    {
        public PlatformAccess(bool hasAcpi, AcpiTables acpi, ulong directMapOffset, delegate*<PhysAddr, ulong, VirtAddr> mapDevice)
        {
            HasAcpi = hasAcpi;
            Acpi = acpi;
            DirectMapOffset = directMapOffset;
            MapDevice = mapDevice;
        }

        public bool HasAcpi { get; }

        public AcpiTables Acpi { get; }

        public ulong DirectMapOffset { get; }

        /// <summary>Maps device registers uncached and never executable, and returns where the first byte is.</summary>
        public delegate*<PhysAddr, ulong, VirtAddr> MapDevice { get; }
    }
}
