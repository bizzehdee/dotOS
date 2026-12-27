namespace DotKernel.Hal.Acpi
{
    // A Generic Address Structure (ACPI spec, "Generic Address Structure (GAS)"): 12 bytes naming an
    // address space, the register's width and offset in bits, an access size, and a 64-bit address.
    internal readonly unsafe struct GenericAddress
    {
        public const int Length = 12;
        public const byte SpaceSystemMemory = 0;
        public const byte SpaceSystemIo = 1;

        public GenericAddress(byte* data)
        {
            Space = data[0];
            BitWidth = data[1];
            BitOffset = data[2];
            AccessSize = data[3];
            Address = LittleEndian.ReadUInt64(data + 4);
        }

        public GenericAddress(byte space, ulong address)
        {
            Space = space;
            BitWidth = 0;
            BitOffset = 0;
            AccessSize = 0;
            Address = address;
        }

        public byte Space { get; }

        public byte BitWidth { get; }

        public byte BitOffset { get; }

        public byte AccessSize { get; }

        public ulong Address { get; }
    }
}
