using Internal.Runtime.CompilerHelpers;
using System.Runtime;
using System.Runtime.CompilerServices;
using DotOS.User.Runtime;
using DotOS.User.Runtime.Gc;

namespace DotKernel.Core.Rt
{
    /// <summary>
    /// The allocation helpers ILC calls for <c>new</c>, in a user program (#30); the shared helpers (<c>Strings</c>) call
    /// <see cref="NewArray"/> by this name, as in the kernel. Objects come from the garbage-collected heap (#43,
    /// <see cref="GcHeap"/>). Each thread makes small ones of blocks of its own (#230, <see cref="ThreadBlocks"/>), which it takes from the heap
    /// a few at a time; for that, and for every larger object, there is one lock, which the collector also holds. So the collector sees no larger object
    /// half made, and of a small one the thread's record tells it. When the heap is due, or its page source refuses, the allocating thread collects first. Running out of memory even then ends the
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

        /// <summary>For a thread that is about to end: what it has not used goes back to the heap.</summary>
        public static void GiveBackBlocks(ThreadRecord* record)
        {
            s_lock.Enter();
            fixed (GcHeap* heap = &s_heap)
                record->Blocks.GiveBack(heap);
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
                RuntimeFailure.Throw(length < 0 ? ExceptionKind.Overflow : ExceptionKind.OutOfMemory, null);
            return Allocate(type, bytes, (uint)length, isArray: true);
        }

        private static object Allocate(MethodTable* type, ulong bytes, uint length, bool isArray)
        {
            var sizeClass = SizeClasses.For(bytes);
            var record = Thread.CurrentRecord;
            // A thread that Thread.Start did not make has no record.
            if (sizeClass < 0 || sizeClass >= ThreadBlocks.Classes || record == null)
                return AllocateShared(type, bytes, length, isArray);

            var block = record->Blocks.Take(sizeClass);
            if (block != 0)
                Describe(block, type, length, isArray);
            record->Blocks.Made();
            return block != 0 ? ObjectOf(block) : FillAndAllocate(record, sizeClass, type, length, isArray);
        }

        private static object FillAndAllocate(ThreadRecord* record, int sizeClass, MethodTable* type, uint length, bool isArray)
        {
            ulong block = 0;
            s_lock.Enter();
            fixed (GcHeap* heap = &s_heap)
            {
                if (heap->ShouldCollect)
                    Collector.Collect(heap);
                var blocks = heap->TakeBlocks(sizeClass, record->Blocks.NextFill(sizeClass));
                if (blocks == 0)
                {
                    Collector.Collect(heap);
                    blocks = heap->TakeBlocks(sizeClass, record->Blocks.NextFill(sizeClass));
                }

                // The first is taken before anyone can collect again and get them all back.
                if (blocks != 0)
                {
                    record->Blocks.Fill(sizeClass, blocks);
                    block = record->Blocks.Take(sizeClass);
                    Describe(block, type, length, isArray);
                    record->Blocks.Made();
                }
            }

            s_lock.Exit();
            if (block == 0)
                RuntimeFailure.Throw(ExceptionKind.OutOfMemory, null);
            return ObjectOf(block);
        }

        private static object AllocateShared(MethodTable* type, ulong bytes, uint length, bool isArray)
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
                    Describe(block, type, length, isArray);
            }

            s_lock.Exit();
            if (block == 0)
                RuntimeFailure.Throw(ExceptionKind.OutOfMemory, null);
            return ObjectOf(block);
        }

        // The type last: with it the block is an object to the collector.
        private static void Describe(ulong block, MethodTable* type, uint length, bool isArray)
        {
            if (isArray)
                *(uint*)(block + MethodTable.ObjectHeaderSize + ArrayLengthOffset) = length;
            *(MethodTable**)(block + MethodTable.ObjectHeaderSize) = type;
        }

        private static object ObjectOf(ulong block)
        {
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
