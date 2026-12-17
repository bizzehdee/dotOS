namespace DotKernel.Hal.Acpi
{
    // Where the ACPI power-management timer's 3.579545 MHz counter is read: an I/O port or a memory
    // address, and whether the counter has 32 bits or 24.
    internal readonly struct PmTimerBlock
    {
        public PmTimerBlock(bool isPort, ulong address, bool is32Bit)
        {
            IsPort = isPort;
            Address = address;
            Is32Bit = is32Bit;
        }

        public bool IsPort { get; }

        public ulong Address { get; }

        public bool Is32Bit { get; }
    }
}
