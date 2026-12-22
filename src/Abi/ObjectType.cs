namespace DotKernel.Abi
{
    /// <summary>
    /// The kinds of kernel object a capability can name (#33, plan M7). Shared by the kernel and user images. Values are
    /// permanent, like syscall numbers: append only.
    /// </summary>
    internal enum ObjectType : ulong
    {
        None = 0,
        Endpoint = 1,
        Notification = 2,
        MemoryObject = 3,
        AddressSpace = 4,
        Thread = 5,
        Process = 6,
        IrqHandler = 7,

        /// <summary>x86 only.</summary>
        IoPortRange = 8,
        MmioRegion = 9,

        /// <summary>
        /// One device's allowance (#53; reserved as DmaRegion until then): its requester id, and the DMA pages and MSIs its
        /// driver may allocate for it without the hardware root.
        /// </summary>
        DeviceGrant = 10,

        /// <summary>The root of hardware authority (#54): what MMIO regions, I/O port ranges, IRQs, MSIs and DMA memory are carved from.</summary>
        HardwareRoot = 11,

        /// <summary>The serial port the kernel logs to (#149), carved once from the hardware root: read it and write to it.</summary>
        SerialConsole = 12,

        /// <summary>Checked access to the memory, ports and PCI configuration space firmware's code names (#63), done by the kernel.</summary>
        FirmwareRegions = 13,
    }
}
