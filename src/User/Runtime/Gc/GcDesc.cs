using DotKernel.Core.Rt;

namespace DotKernel.User.Runtime.Gc
{
    /// <summary>Called for each reference slot of an object (#43).</summary>
    internal unsafe interface IReferenceVisitor
    {
        void Visit(ulong* slot);
    }

    /// <summary>
    /// Finds an object's reference fields from the GCDesc ILC emits just before every MethodTable whose type contains
    /// references (#43; dotnet/runtime v11.0.1 GCDescEncoder.cs, read as CoreCLR's gcdesc.h does). The word at
    /// MethodTable - 8 is the series count N.
    /// <list type="bullet">
    /// <item>N &gt; 0: N pairs (size, offset) below it, the highest at MethodTable - 24 with its offset above its size. A
    /// series covers <c>size + object size</c> bytes of references from <c>offset</c>, both from the object's MethodTable
    /// pointer; the object size is BaseSize plus length × ComponentSize, header included.</item>
    /// <item>N &lt; 0 (an array of structs holding references): the start offset at MethodTable - 16, then -N items of
    /// two half-words, 32 bits each on a 64-bit target (pointer count, then bytes to skip), at MethodTable - 24, - 32, …,
    /// repeated over each element until the object's end.</item>
    /// </list>
    /// Pure: compiled into the user runtime and into tests/Host.
    /// </summary>
    internal static unsafe class GcDesc
    {
        public const ulong HeaderBytes = 8;

        /// <summary>The bytes an object takes, header included, rounded up to 8.</summary>
        public static ulong ObjectBytes(byte* obj)
        {
            var type = *(MethodTable**)obj;
            ulong size = type->BaseSize;
            if (type->HasComponentSize)
                size += (ulong)*(uint*)(obj + 8) * type->ComponentSize;
            return (size + 7) & ~7UL;
        }

        /// <summary>Visits every reference slot of the object whose MethodTable pointer is at <paramref name="obj"/>.</summary>
        public static void Scan<T>(byte* obj, ref T visitor) where T : struct, IReferenceVisitor
        {
            var type = *(MethodTable**)obj;
            if (!type->ContainsReferences)
                return;
            var size = ObjectBytes(obj);
            var top = (long*)type;
            var count = top[-1];
            if (count > 0)
            {
                var series = top - 3;
                for (long i = 0; i < count; i++, series -= 2)
                {
                    var bytes = (ulong)(series[0] + (long)size);
                    var slot = (ulong*)(obj + series[1]);
                    var end = (ulong*)((byte*)slot + bytes);
                    for (; slot < end; slot++)
                        visitor.Visit(slot);
                }

                return;
            }

            var items = (uint*)(top - 3);
            var cursor = obj + top[-2];
            var limit = obj + size - HeaderBytes;
            while (cursor < limit)
            {
                for (long i = 0; i > count; i--)
                {
                    var item = items + 2 * i;     // item i lies 8 × |i| bytes below the first
                    var stop = (ulong*)cursor + item[0];
                    for (var slot = (ulong*)cursor; slot < stop; slot++)
                        visitor.Visit(slot);
                    cursor = (byte*)stop + item[1];
                }
            }
        }
    }
}
