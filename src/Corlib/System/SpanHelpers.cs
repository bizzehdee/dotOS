using System.Runtime.CompilerServices;

namespace System
{
    // The JIT calls these for block copies and initialisation (struct copies, zeroing locals), so they
    // must be correct and must not themselves compile to calls back into these helpers.
    internal static class SpanHelpers
    {
        internal static void Memmove(ref byte destination, ref byte source, nuint length)
        {
            if (Unsafe.AreSame(ref destination, ref source) || length == 0)
                return;

            if (Unsafe.IsAddressLessThan(ref destination, ref source))
            {
                for (nuint i = 0; i < length; i++)
                    Unsafe.AddByteOffset(ref destination, i) = Unsafe.AddByteOffset(ref source, i);
            }
            else
            {
                for (nuint i = length; i > 0; i--)
                    Unsafe.AddByteOffset(ref destination, i - 1) = Unsafe.AddByteOffset(ref source, i - 1);
            }
        }

        internal static void Fill(ref byte destination, byte value, nuint length)
        {
            for (nuint i = 0; i < length; i++)
                Unsafe.AddByteOffset(ref destination, i) = value;
        }

        internal static void ClearWithoutReferences(ref byte destination, nuint length)
            => Fill(ref destination, 0, length);
    }
}
