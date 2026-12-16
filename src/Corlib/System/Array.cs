using System.Runtime.CompilerServices;

namespace System
{
    public abstract class Array
    {
        // The runtime's array header after the MethodTable pointer: a 32-bit length, then padding to 8 bytes.
#pragma warning disable CS0169, CS0649
        private readonly int _length;
        private readonly int _padding;
#pragma warning restore CS0169, CS0649

        public int Length => _length;

        internal ref byte GetRawData() => ref Unsafe.As<RawArrayData>(this).Data;
    }
}
