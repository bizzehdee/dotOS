using System.Runtime;
using System.Runtime.CompilerServices;
using System.Threading;
using DotOS.Abi;
using DotKernel.Core.Rt;

namespace DotOS.User.Runtime.Gc
{
    /// <summary>
    /// Stop-the-world collection for this process (#43, plan §2 M8). The allocating thread collects, holding the allocation
    /// lock: it takes the thread-record lock, suspends every other running thread (<c>ThreadSuspend</c>), marks from the
    /// roots (every thread's registers and stack, conservatively; its record's roots; the image's statics and frozen
    /// objects), sweeps, resumes them, and only then hands memory back to the page heap, whose lock a stopped thread may
    /// hold. Only threads started by <see cref="Thread.Start"/> are known to it.
    /// </summary>
    internal static unsafe class Collector
    {
        private const int SavedRegisters = 13;
        private const int ClearedWords = 1024;

        private static ulong s_cleared;

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_gc_save_registers")]
        private static extern void SaveRegisters(ulong* buffer);

        /// <summary>Collects. The caller holds the allocation lock.</summary>
        public static void Collect(GcHeap* heap)
        {
            ClearStackBelow();
            Run(heap);
        }

        // Zeroes the stack just below this frame, where the collector's own frames are about to go. Frames of calls that
        // have returned leave addresses behind there, and the collector's frames do not write every slot they own, so
        // without this a conservative scan of them could keep dead objects alive (seen: a dropped array kept by a stale
        // slot). Boehm's collector clears the stack for the same reason.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ClearStackBelow()
        {
            var area = stackalloc ulong[ClearedWords];
            for (var i = 0; i < ClearedWords; i++)
                area[i] = 0;
            Volatile.Write(ref s_cleared, area[ClearedWords - 1]);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Run(GcHeap* heap)
        {
            heap->BeginCollection();
            ThreadRecords.Enter();
            var self = Thread.CurrentRecord;
            for (var record = ThreadRecords.First; record != null; record = record->Next)
            {
                if (record != self && record->State == ThreadRecord.Running && record->Handle != 0)
                    record->Suspended = Syscalls.ThreadSuspend(record->Handle) == Status.Ok;
            }

            MarkOwnStack(heap, self->StackHigh);
            for (var record = ThreadRecords.First; record != null; record = record->Next)
                MarkThread(heap, record, self);
            // Only now: reading a thread's registers also waits until it has stopped.
            for (var record = ThreadRecords.First; record != null; record = record->Next)
                record->Blocks.Settle(heap, isStopped: record == self || record->Suspended || record->State != ThreadRecord.Running);
            Roots.MarkImage(heap);
            heap->Drain();
            heap->Sweep();

            for (var record = ThreadRecords.First; record != null; record = record->Next)
            {
                if (record->Suspended)
                {
                    Syscalls.ThreadResume(record->Handle);
                    record->Suspended = false;
                }
            }

            ThreadRecords.Exit();
            heap->ReleasePending();
        }

        // A thread's record roots, and for a suspended thread that is still running managed code its registers and stack.
        private static void MarkThread(GcHeap* heap, ThreadRecord* record, ThreadRecord* self)
        {
            if (record->State == ThreadRecord.Free)
                return;
            heap->Mark((ulong)record->Start);
            heap->Mark((ulong)record->ThreadStatics);
            if (record->InlinedSlot != 0)
                heap->Mark(*(ulong*)record->InlinedSlot);
            if (record == self || !record->Suspended || record->State != ThreadRecord.Running)
                return;

            // A thread that has not yet taken its start delegate has nothing live on its stack (the delegate is a record
            // root), and may never have entered user mode, so it has no frame to read. Any other must be read: ThreadSuspend
            // counts a thread blocked in the kernel as suspended, and one whose wait ends then runs kernel code on its way
            // to stopping, while ThreadGetState gives WouldBlock. It stops (or blocks again) soon; skipping its stack then
            // freed live objects (seen: the main thread's Thread array, under gc-stress).
            if (record->Start != 0)
                return;
            ThreadRegisters registers;
            var status = Syscalls.ThreadGetState(record->Handle, &registers);
            while (status == Status.WouldBlock)
            {
                Syscalls.Yield();
                status = Syscalls.ThreadGetState(record->Handle, &registers);
            }

            if (status != Status.Ok)
                RuntimeFailure.Now("the collector could not read a suspended thread's registers");
            for (var i = 0; i < ThreadRegisters.GeneralCount; i++)
                heap->Mark(registers.General[i]);
            var stackPointer = registers.StackPointer;
            if (stackPointer >= record->StackLow && stackPointer <= record->StackHigh)
                MarkRange(heap, stackPointer, record->StackHigh);
        }

        // This thread's callee-saved registers (its callers' values, unless a frame saved them on the stack, which is
        // scanned), then its stack from below this frame to the top.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void MarkOwnStack(GcHeap* heap, ulong stackHigh)
        {
            var saved = stackalloc ulong[SavedRegisters];
            SaveRegisters(saved);
            for (var i = 0; i < SavedRegisters; i++)
                heap->Mark(saved[i]);
            MarkRange(heap, (ulong)saved, stackHigh);
        }

        private static void MarkRange(GcHeap* heap, ulong low, ulong high)
        {
            for (var word = (ulong*)(low & ~7UL); word < (ulong*)high; word++)
                heap->Mark(*word);
        }
    }
}
