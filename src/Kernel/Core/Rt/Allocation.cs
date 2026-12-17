using System.Runtime;
using System.Runtime.CompilerServices;
using DotKernel.Core.Mm;

namespace DotKernel.Core.Rt
{
    // The allocation helpers ILC calls for `new` (dotnet/runtime v11.0.1, nativeaot/Runtime/portable.cpp):
    // a zeroed block from the kernel heap, with the MethodTable set and, for an array, the length. The
    // object is at block + 8, after its header. Running out of memory panics; `new` never returns null
    // (plan §21, "Kernel out of memory").
    internal static unsafe class Allocation
    {
        private const ulong ArrayLengthOffset = 8;     // after the MethodTable pointer

        [RuntimeExport("RhpNewFast")]
        internal static object NewObject(MethodTable* type)
        {
            EnsureHeap();
            if (!MethodTable.TryGetAllocationSize(type, 0, out var bytes))
                RuntimeFailure.Now("bad object size");
            var block = Block(KernelHeap.AllocateForType((ulong)type, bytes));
            return Finish(block, type);
        }

        [RuntimeExport("RhpNewArrayFast")]
        internal static object NewArray(MethodTable* type, nint length) => NewAnyArray(type, length);

        [RuntimeExport("RhpNewPtrArrayFast")]
        private static object NewPointerArray(MethodTable* type, nint length) => NewAnyArray(type, length);

        private static object NewAnyArray(MethodTable* type, nint length)
        {
            EnsureHeap();
            if (!MethodTable.TryGetAllocationSize(type, length, out var bytes))
                RuntimeFailure.Now("array length out of range");
            var block = Block(KernelHeap.AllocateForArray(bytes));
            *(uint*)(block + MethodTable.ObjectHeaderSize + ArrayLengthOffset) = (uint)length;
            return Finish(block, type);
        }

        private static ulong Block(ulong block)
        {
            if (block == 0)
                RuntimeFailure.Now("out of kernel memory");
            return block;
        }

        private static void EnsureHeap()
        {
            if (!KernelHeap.Ready)
                RuntimeFailure.Now("allocation before the kernel heap exists");
        }

        private static object Finish(ulong block, MethodTable* type)
        {
            var objectAddress = (nint)(block + MethodTable.ObjectHeaderSize);
            *(MethodTable**)objectAddress = type;
            return Unsafe.As<nint, object>(ref objectAddress);
        }
    }
}
