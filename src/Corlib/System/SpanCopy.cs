using System.Runtime.CompilerServices;

namespace System
{
    // The copy behind Span<T>.CopyTo and ReadOnlySpan<T>.CopyTo: element by element, so a T holding
    // references is stored through the write barrier, forwards when the destination starts below the
    // source and backwards otherwise, so overlapping spans copy as if through a temporary.
    internal static class SpanCopy
    {
        internal static void Copy<T>(ref T source, ref T destination, int length)
        {
            if (length == 0 || Unsafe.AreSame(ref source, ref destination))
                return;

            if (Unsafe.IsAddressLessThan(ref destination, ref source))
            {
                for (var i = 0; i < length; i++)
                    Unsafe.Add(ref destination, (nint)(uint)i) = Unsafe.Add(ref source, (nint)(uint)i);
            }
            else
            {
                for (var i = length - 1; i >= 0; i--)
                    Unsafe.Add(ref destination, (nint)(uint)i) = Unsafe.Add(ref source, (nint)(uint)i);
            }
        }
    }
}
