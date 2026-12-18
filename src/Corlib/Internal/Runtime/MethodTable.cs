using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Internal.Runtime
{
    /// <summary>
    /// The start of a NativeAOT MethodTable, as far as the corlib reads one (#44). ILC also names this type in the
    /// <c>__GetFieldHelper</c> it injects into value types once <c>Object.Equals</c> exists (GetFieldHelperMethodOverride.cs),
    /// and RyuJIT expands <see cref="Of{T}"/> to <typeparamref name="T"/>'s MethodTable.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct MethodTable
    {
        private const uint HasComponentSizeFlag = 0x8000_0000;
        private const uint ElementTypeMask = 0x7C00_0000;
        private const int ElementTypeShift = 26;
        private const uint FirstReferenceElementType = 0x14;     // EETypeElementType.Class

        internal uint Flags;
        internal uint BaseSize;

        [Intrinsic]
        internal static MethodTable* Of<T>() => null;

        internal bool IsValueType => ((Flags & ElementTypeMask) >> ElementTypeShift) < FirstReferenceElementType;

        // A value type's field bytes: base size less the header and MethodTable pointer, less the padding the extra flags record.
        internal uint ValueTypeSize
        {
            get
            {
                var flagsEx = (Flags & HasComponentSizeFlag) != 0 ? 0u : Flags & 0xFFFF;
                return BaseSize - (uint)(2 * sizeof(nint)) - ((flagsEx & 0xE0) >> 5);
            }
        }

        internal static MethodTable* OfObject(object obj) => *(MethodTable**)Unsafe.As<object, nint>(ref obj);
    }
}

namespace System.Runtime.CompilerServices
{
    // Overlays an object to reach its first field (ILC names it in the __GetFieldHelper it injects into attributes, #44).
    internal sealed class RawData
    {
#pragma warning disable CS0649
        public byte Data;
#pragma warning restore CS0649
    }
}
