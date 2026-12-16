using System.Runtime.InteropServices;

namespace DotKernel.Core.Rt
{
    // The start of a NativeAOT MethodTable, as ILC lays it out (dotnet/runtime v11.0.1,
    // nativeaot/Runtime/inc/MethodTable.h): a 32-bit flags word whose low 16 bits are the component size
    // when bit 31 is set, then the 32-bit base size. Base size counts the 8-byte object header that sits
    // before the object, so a block of BaseSize bytes holds the object at block + 8. Pure: compiled into
    // the kernel and into tests/Host.
    [StructLayout(LayoutKind.Sequential)]
    internal struct MethodTable
    {
        public const uint HasComponentSizeFlag = 0x8000_0000;
        public const ulong ObjectHeaderSize = 8;

        // The largest array length .NET allows (int.MaxValue, spelled out for the kernel's corlib).
        private const long MaxLength = 0x7FFF_FFFF;

        public uint Flags;
        public uint BaseSize;

        public readonly bool HasComponentSize => (Flags & HasComponentSizeFlag) != 0;

        public readonly ushort ComponentSize => HasComponentSize ? (ushort)Flags : (ushort)0;

        // The bytes an instance needs, header included, rounded up to 8: BaseSize for an object,
        // BaseSize + length x ComponentSize for an array. False for a negative or oversized length.
        public static unsafe bool TryGetAllocationSize(MethodTable* type, long length, out ulong bytes)
        {
            bytes = 0;
            if (length < 0 || length > MaxLength)
                return false;
            var size = (ulong)type->BaseSize + (ulong)length * type->ComponentSize;
            bytes = (size + 7) & ~7UL;
            return true;
        }
    }
}
