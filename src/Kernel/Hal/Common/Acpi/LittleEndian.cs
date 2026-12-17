namespace DotKernel.Hal.Acpi
{
    // ACPI fields are little-endian and often unaligned (an XSDT's 8-byte entries start at offset 36), and
    // riscv64 may trap on an unaligned load, so fields are read a byte at a time.
    internal static unsafe class LittleEndian
    {
        public static ushort ReadUInt16(byte* p) => (ushort)(p[0] | (p[1] << 8));

        public static uint ReadUInt32(byte* p) => p[0] | ((uint)p[1] << 8) | ((uint)p[2] << 16) | ((uint)p[3] << 24);

        public static ulong ReadUInt64(byte* p) => ReadUInt32(p) | ((ulong)ReadUInt32(p + 4) << 32);
    }
}
