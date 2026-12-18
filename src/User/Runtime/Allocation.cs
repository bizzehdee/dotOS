using System.Runtime;
using System.Runtime.CompilerServices;
using DotKernel.User.Runtime;

namespace DotKernel.Core.Rt
{
    /// <summary>
    /// The allocation helpers ILC calls for <c>new</c>, in a user program (#30); the shared helpers (<c>Strings</c>) call
    /// <see cref="NewArray"/> by this name, as in the kernel. Until the GC (#43), objects come from 1 MiB page-heap chunks
    /// by a bump pointer under a lock and are never freed; an object too big for a chunk gets pages of its own. Fresh
    /// pages are zero, so objects start zeroed. Running out of memory ends the program through <see cref="RuntimeFailure"/>,
    /// since <c>new</c> never returns null.
    /// </summary>
    internal static unsafe class Allocation
    {
        private const ulong ArrayLengthOffset = 8;     // after the MethodTable pointer
        private const ulong ChunkPages = 256;
        private const ulong ChunkBytes = ChunkPages * PageHeap.PageBytes;

        private static Lock s_lock;
        private static ulong s_next;
        private static ulong s_end;

        [RuntimeExport("RhpNewFast")]
        internal static object NewObject(MethodTable* type)
        {
            if (!MethodTable.TryGetAllocationSize(type, 0, out var bytes))
                RuntimeFailure.Now("bad object size");
            return Finish(Allocate(bytes), type);
        }

        [RuntimeExport("RhpNewArrayFast")]
        internal static object NewArray(MethodTable* type, nint length) => NewAnyArray(type, length);

        [RuntimeExport("RhpNewPtrArrayFast")]
        private static object NewPointerArray(MethodTable* type, nint length) => NewAnyArray(type, length);

        private static object NewAnyArray(MethodTable* type, nint length)
        {
            if (!MethodTable.TryGetAllocationSize(type, length, out var bytes))
                RuntimeFailure.Now("array length out of range");
            var block = Allocate(bytes);
            *(uint*)(block + MethodTable.ObjectHeaderSize + ArrayLengthOffset) = (uint)length;
            return Finish(block, type);
        }

        // A zeroed block of `bytes` (a multiple of 8, header included).
        private static ulong Allocate(ulong bytes)
        {
            ulong block;
            if (bytes > ChunkBytes / 2)
            {
                block = PageHeap.Allocate((bytes + PageHeap.PageBytes - 1) / PageHeap.PageBytes);
            }
            else
            {
                s_lock.Enter();
                if (bytes > s_end - s_next)
                {
                    var chunk = PageHeap.Allocate(ChunkPages);
                    s_next = chunk;
                    s_end = chunk == 0 ? 0 : chunk + ChunkBytes;
                }

                block = s_next;
                if (block != 0)
                    s_next += bytes;
                s_lock.Exit();
            }

            if (block == 0)
                RuntimeFailure.Now("out of memory");
            return block;
        }

        private static object Finish(ulong block, MethodTable* type)
        {
            var objectAddress = (nint)(block + MethodTable.ObjectHeaderSize);
            *(MethodTable**)objectAddress = type;
            return Unsafe.As<nint, object>(ref objectAddress);
        }
    }
}
