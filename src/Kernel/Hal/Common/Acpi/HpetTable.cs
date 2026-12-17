namespace DotKernel.Hal.Acpi
{
    // The ACPI HPET description table (IA-PC HPET specification 1.0a, "ACPI Table"): the event timer
    // block's registers, always in system memory.
    internal static unsafe class HpetTable
    {
        public const uint Signature = 0x5445_5048;     // "HPET"

        private const int BaseAddressOffset = 40;

        public static bool TryReadBase(byte* table, uint length, out ulong address)
        {
            address = 0;
            if (length < BaseAddressOffset + GenericAddress.Length)
                return false;

            var registers = new GenericAddress(table + BaseAddressOffset);
            if (registers.Space != GenericAddress.SpaceSystemMemory || registers.Address == 0)
                return false;

            address = registers.Address;
            return true;
        }
    }
}
