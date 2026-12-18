using System.Runtime;
using System.Runtime.CompilerServices;
using DotKernel.User.Runtime;
using DotKernel.User.Runtime.Gc;

namespace DotKernel.Core.Rt
{
    /// <summary>
    /// The allocation helpers ILC calls for <c>new</c>, in a user program (#30); the shared helpers (<c>Strings</c>) call
    /// <see cref="NewArray"/> by this name, as in the kernel. Objects come from the garbage-collected heap (#43,
    /// <see cref="GcHeap"/>) under one lock, which the collector also holds: a block is taken, zeroed and given its
    /// MethodTable (and length) before the lock is let go, so the collector never sees a half-made object. When the heap
    /// is due, or its page source refuses, the allocating thread collects first. Running out of memory even then ends the
    /// program through <see cref="RuntimeFailure"/>, since <c>new</c> never returns null.
    /// </summary>
    internal static unsafe class Allocation
    {
        private const ulong ArrayLengthOffset = 8;     // after the MethodTable pointer

        private static Lock s_lock;
        private static GcHeap s_heap;

        /// <summary>Connects the heap to the page heap. Before the first allocation.</summary>
        public static void Initialise()
        {
            fixed (GcHeap* heap = &s_heap)
                heap->Initialise(&AllocatePages, &FreePages);
        }

        [RuntimeExport("RhpNewFast")]
        internal static object NewObject(MethodTable* type)
        {
            if (!MethodTable.TryGetAllocationSize(type, 0, out var bytes))
                RuntimeFailure.Now("bad object size");
            return Allocate(type, bytes, 0, isArray: false);
        }

        [RuntimeExport("RhpNewArrayFast")]
        internal static object NewArray(MethodTable* type, nint length) => NewAnyArray(type, length);

        [RuntimeExport("RhpNewPtrArrayFast")]
        private static object NewPointerArray(MethodTable* type, nint length) => NewAnyArray(type, length);

        /// <summary>Collects now (for tests and callers that know a good moment).</summary>
        public static void Collect()
        {
            s_lock.Enter();
            fixed (GcHeap* heap = &s_heap)
                Collector.Collect(heap);
            s_lock.Exit();
        }

        /// <summary>The heap's figures, read under the lock.</summary>
        public static GcStatistics Statistics()
        {
            s_lock.Enter();
            var statistics = new GcStatistics
            {
                Collections = s_heap.Collections,
                CommittedBytes = s_heap.CommittedBytes,
                LiveBytes = s_heap.LiveBytes,
                Segments = (ulong)s_heap.SegmentCount,
                Overflowed = s_heap.Overflowed,
            };
            s_lock.Exit();
            return statistics;
        }

        private static object NewAnyArray(MethodTable* type, nint length)
        {
            if (!MethodTable.TryGetAllocationSize(type, length, out var bytes))
                RuntimeFailure.Now("array length out of range");
            return Allocate(type, bytes, (uint)length, isArray: true);
        }

        private static object Allocate(MethodTable* type, ulong bytes, uint length, bool isArray)
        {
            ulong block;
            s_lock.Enter();
            fixed (GcHeap* heap = &s_heap)
            {
                if (heap->ShouldCollect)
                    Collector.Collect(heap);
                block = heap->Allocate(bytes);
                if (block == 0)
                {
                    Collector.Collect(heap);
                    block = heap->Allocate(bytes);
                }

                if (block != 0)
                {
                    *(MethodTable**)(block + MethodTable.ObjectHeaderSize) = type;
                    if (isArray)
                        *(uint*)(block + MethodTable.ObjectHeaderSize + ArrayLengthOffset) = length;
                }
            }

            s_lock.Exit();
            if (block == 0)
                RuntimeFailure.Now("out of memory");
            var objectAddress = (nint)(block + MethodTable.ObjectHeaderSize);
            return Unsafe.As<nint, object>(ref objectAddress);
        }

        private static ulong AllocatePages(ulong pages) => PageHeap.Allocate(pages);

        private static void FreePages(ulong address) => PageHeap.Free(address);
    }

    /// <summary>The garbage-collected heap's figures (#43).</summary>
    internal struct GcStatistics
    {
        public ulong Collections;
        public ulong CommittedBytes;
        public ulong LiveBytes;
        public ulong Segments;
        public bool Overflowed;
    }
}
