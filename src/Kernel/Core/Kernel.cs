using System.Runtime.CompilerServices;
using DotKernel.Core.Mm;
using DotKernel.Core.Rt;

namespace DotKernel.Core
{
    // What kernel code calls for memory it allocated with `new` (plan M2): the kernel has no GC (plan D4),
    // so every object is given back explicitly once nothing refers to it.
    internal static unsafe class Kernel
    {
        // Gives `obj` back to the kernel heap; null does nothing. Freeing an object twice, or one the heap
        // did not allocate, panics. Using `obj` afterwards is a bug the type system cannot catch: kernel
        // code that frees an object must own its only reference.
        public static void Free(object obj)
        {
            if (obj == null)
                return;
            var address = (ulong)Unsafe.As<object, nint>(ref obj);
            KernelHeap.Free(address - MethodTable.ObjectHeaderSize);
        }
    }
}
