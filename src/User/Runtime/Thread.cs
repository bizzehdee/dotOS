using System;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DotOS.Abi;
using System.Threading;
using DotKernel.Core.Rt;
using DotOS.User.Runtime.Gc;

namespace DotOS.User.Runtime
{
    /// <summary>
    /// A thread of this process (#42). Each runs on one page-heap allocation: an unmapped guard page, its stack, and its
    /// TLS block at the top, laid out like the kernel's for the main thread and filled from the image's template. A thread
    /// ends when its delegate returns: it closes its own stack object, marks its record finished and wakes any joiner,
    /// all in registers (<c>dk_thread_finish</c>). Its handle, address range and record go back at <see cref="Join"/>, or
    /// at a later <see cref="Start"/> for a thread nobody joins. As in .NET, where threads are foreground by default, the
    /// process ends with its last thread.
    /// </summary>
    public sealed unsafe class Thread
    {
        public const ulong DefaultStackBytes = 256 * 1024;

        private readonly ThreadRecord* _record;
        private readonly int _generation;

        private Thread(ThreadRecord* record)
        {
            _record = record;
            _generation = record->Generation;
        }

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_current_thread_slot")]
        private static extern ThreadRecord** CurrentSlot();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_thread_finish")]
        private static extern void Finish(ulong stack, int* state, int finished);

        /// <summary>The calling thread's record.</summary>
        internal static ThreadRecord* CurrentRecord => *CurrentSlot();

        /// <summary>
        /// Starts <paramref name="start"/> on a new thread with a stack of at least <paramref name="stackBytes"/>; null
        /// when memory, the quota or the kernel refuses, also after a collection (#160).
        /// </summary>
        public static Thread Start(Action start, ulong stackBytes = DefaultStackBytes) => Start(start, stackBytes, isBackground: false);

        /// <summary>As <see cref="Start(Action, ulong)"/>, but it does not keep the program alive: that ends with its last other thread (#251).</summary>
        public static Thread StartBackground(Action start) => Start(start, DefaultStackBytes, isBackground: true);

        /// <param name="isBackground">It does not keep the program alive: that ends with its last other thread (#231).</param>
        internal static Thread Start(Action start, ulong stackBytes, bool isBackground)
        {
            if (start == null)
                return null;
            var thread = TryStart(start, stackBytes, isBackground);
            if (thread != null)
                return thread;
            Allocation.Collect();
            return TryStart(start, stackBytes, isBackground);
        }

        private static Thread TryStart(Action start, ulong stackBytes, bool isBackground)
        {
            ThreadRecords.ReapFinished();

            var layout = ImageTls.Layout;
            var stackPages = (stackBytes + PageHeap.PageBytes - 1) / PageHeap.PageBytes;
            var tlsPages = (layout.BlockBytes + layout.BlockAlign + PageHeap.PageBytes - 1) / PageHeap.PageBytes;
            var region = PageHeap.Allocate(stackPages + tlsPages, guardPages: 1);
            if (region == 0)
                return null;

            var tlsStart = region + stackPages * PageHeap.PageBytes;
            var block = (tlsStart + layout.BlockAlign - 1) & ~(layout.BlockAlign - 1);
            var threadPointer = ImageTls.Fill(block);
            var stackTop = tlsStart & ~15UL;
            if (ImageTls.Machine == ImageTls.MachineX64)
                stackTop -= 8;     // as if called: rsp + 8 is 16-byte aligned at a function's entry

            var record = ThreadRecords.Take();
            if (record == null)
            {
                PageHeap.Free(region);
                return null;
            }

            record->StackLow = region;
            record->StackHigh = tlsStart;
            record->Region = region;
            record->Memory = PageHeap.HandleOf(region);
            record->IsBackground = isBackground;
            object startObject = start;
            record->Start = Unsafe.As<object, nint>(ref startObject);

            delegate* unmanaged<ThreadRecord*, void> entry = &Run;
            if (Syscalls.ThreadCreate(0, (ulong)entry, stackTop, (ulong)record, threadPointer, out var handle) != Status.Ok)
            {
                record->Start = 0;
                ThreadRecords.Give(record);
                PageHeap.Free(region);
                return null;
            }

            record->Handle = handle;
            LiveThreads.Count(isBackground, 1);
            if (Syscalls.ThreadStart(handle) != Status.Ok)
            {
                LiveThreads.Count(isBackground, -1);
                record->Start = 0;
                Syscalls.CapClose(handle);
                ThreadRecords.Give(record);
                PageHeap.Free(region);
                return null;
            }

            return new Thread(record);
        }

        /// <summary>Waits until the thread has ended, then gives back what it held.</summary>
        public void Join()
        {
            while (_record->Generation == _generation)
            {
                var state = _record->State;
                if (state == ThreadRecord.Finished)
                {
                    ThreadRecords.Reap(_record, _generation);
                    return;
                }

                Syscalls.FutexWait((uint*)&_record->State, (uint)state, 0);
            }
        }

        /// <summary>Sleeps for at least <paramref name="milliseconds"/> (a timed futex wait on a private word).</summary>
        public static void Sleep(ulong milliseconds)
        {
            var word = 0u;
            var nanoseconds = milliseconds * 1_000_000;
            if (nanoseconds == 0)
            {
                Syscalls.Yield();
                return;
            }

            while (Syscalls.FutexWait(&word, 0, nanoseconds) == Status.Ok)
            {
                // Nobody wakes this word; a spurious return waits again (the timeout restarts, so it only lengthens).
            }
        }

        /// <summary>Records the main thread, which the kernel started on its own stack and TLS block.</summary>
        internal static bool InitialiseMain(StartInfo* info)
        {
            var record = ThreadRecords.Take();
            if (record == null)
                return false;
            record->StackLow = info->StackLow;
            record->StackHigh = info->StackHigh;
            record->Handle = info->InitialHandleCount > StartInfo.ThreadHandle ? info->InitialHandles[StartInfo.ThreadHandle] : 0;
            *CurrentSlot() = record;
            return true;
        }

        [UnmanagedCallersOnly]
        private static void Run(ThreadRecord* record)
        {
            *CurrentSlot() = record;
            var start = Unsafe.As<nint, object>(ref record->Start);
            record->Start = 0;
            Unsafe.As<Action>(start)();

            // The stack and TLS block go with the memory object: no root may point into them any more, and the collector
            // must not scan a stack being closed (#43). Exiting is set before the stack goes, so a collector that finds
            // this thread running after suspending it knows its stack is still there.
            record->InlinedSlot = 0;
            record->ThreadStatics = 0;
            Allocation.GiveBackBlocks(record);
            LiveThreads.End(record->IsBackground);
            Volatile.Write(ref record->State, ThreadRecord.Exiting);
            Finish(record->Memory, &record->State, ThreadRecord.Finished);
        }

        // ILC's slow path for inlined thread statics (x64, arm64): the first access on a thread allocates its storage
        // object, of the type in ThreadStaticRegion entry 0, into the thread's TLS slot, which the record keeps as a root.
        [RuntimeExport("dk_inlined_thread_static_base")]
        private static object InlinedThreadStaticBase(ref object slot)
        {
            var storage = Allocation.NewObject(ThreadStaticTypes.Get(0));
            CurrentRecord->InlinedSlot = (ulong)Unsafe.AsPointer(ref slot);
            slot = storage;
            return storage;
        }

        // ILC's path for every thread-static access on riscv64: a per-thread array of storage objects by type index.
        [RuntimeExport("dk_thread_static_base")]
        private static object ThreadStaticBase(int index)
        {
            var record = CurrentRecord;
            if (index < 0 || index >= ThreadStaticTypes.Count)
                RuntimeFailure.Now("thread static index out of range");
            if (record->ThreadStatics == 0)
            {
                object created = new object[ThreadStaticTypes.Count];
                record->ThreadStatics = Unsafe.As<object, nint>(ref created);
            }

            var storage = Unsafe.As<object[]>(Unsafe.As<nint, object>(ref record->ThreadStatics));
            var instance = storage[index];
            if (instance == null)
            {
                instance = Allocation.NewObject(ThreadStaticTypes.Get(index));
                storage[index] = instance;
            }

            return instance;
        }
    }

    /// <summary>
    /// One thread's bookkeeping (#42), in non-moving pages the runtime maps (never GC memory): <see cref="State"/> is the
    /// futex a joiner waits on; the object fields hold object addresses the GC (#43) treats as roots.
    /// </summary>
    internal unsafe struct ThreadRecord
    {
        public const int Free = 0;
        public const int Running = 1;
        public const int Finished = 2;

        /// <summary>Past its last managed code, about to close its stack (#43): not scanned.</summary>
        public const int Exiting = 3;

        public int State;
        public int Generation;
        public ulong Handle;
        public ulong StackLow;
        public ulong StackHigh;
        public ulong Region;
        public ulong Memory;

        /// <summary>The start delegate, until the thread takes it.</summary>
        public nint Start;

        /// <summary>riscv64: the object[] of thread-static storage objects by type index.</summary>
        public nint ThreadStatics;

        /// <summary>x64 and arm64: the address of the TLS slot that holds the thread-static storage object.</summary>
        public ulong InlinedSlot;

        /// <summary>Its IPC buffer page (#46), made at its first IPC call; 0 until then.</summary>
        public ulong IpcBuffer;

        /// <summary>The free blocks it makes small objects of (#230).</summary>
        public ThreadBlocks Blocks;

        /// <summary>Whether the program ends although it runs (#231).</summary>
        public bool IsBackground;

        /// <summary>Whether the collector holds a suspension on it (#43), under the record lock.</summary>
        public bool Suspended;

        /// <summary>The exceptions whose handlers are running (#120), the newest first; they lie on its stack.</summary>
        public Exceptions.ActiveException* Active;

        public ThreadRecord* Next;
    }

    /// <summary>The table of <see cref="ThreadRecord"/>s (#42): page-sized blocks chained together, records reused.</summary>
    internal static unsafe class ThreadRecords
    {
        private static Lock s_lock;
        private static ThreadRecord* s_first;

        /// <summary>The first record, for walking every thread with <see cref="ThreadRecord.Next"/> under <see cref="Enter"/>.</summary>
        public static ThreadRecord* First => s_first;

        /// <summary>Holds the table still: no record is taken, given or reaped until <see cref="Exit"/> (the collector, #43).</summary>
        public static void Enter() => s_lock.Enter();

        public static void Exit() => s_lock.Exit();

        /// <summary>A free record, marked running; null when no page can be mapped.</summary>
        public static ThreadRecord* Take()
        {
            s_lock.Enter();
            var record = FindFree();
            if (record == null && AddBlock())
                record = FindFree();
            if (record != null)
            {
                record->State = ThreadRecord.Running;
                record->Handle = 0;
                record->StackLow = record->StackHigh = record->Region = record->Memory = 0;
                record->Start = record->ThreadStatics = 0;
                record->InlinedSlot = 0;
                record->IpcBuffer = 0;
                record->Blocks = default;
                record->Suspended = false;
                record->Active = null;
                record->IsBackground = false;
            }

            s_lock.Exit();
            return record;
        }

        /// <summary>Returns a record that never ran.</summary>
        public static void Give(ThreadRecord* record)
        {
            s_lock.Enter();
            Release(record);
            s_lock.Exit();
        }

        /// <summary>Gives back what a finished thread of generation <paramref name="generation"/> held, unless already done.</summary>
        public static void Reap(ThreadRecord* record, int generation)
        {
            s_lock.Enter();
            if (record->Generation == generation && record->State == ThreadRecord.Finished)
                ReapLocked(record);
            s_lock.Exit();
        }

        /// <summary>Gives back what every finished thread held.</summary>
        public static void ReapFinished()
        {
            s_lock.Enter();
            for (var record = s_first; record != null; record = record->Next)
            {
                if (record->State == ThreadRecord.Finished)
                    ReapLocked(record);
            }

            s_lock.Exit();
        }

        // The thread closed its own stack object, so its handle is stale: the range is forgotten, not freed. Its IPC buffer,
        // a page of its own, is freed: the thread no longer runs.
        private static void ReapLocked(ThreadRecord* record)
        {
            Syscalls.CapClose(record->Handle);
            PageHeap.Forget(record->Region);
            if (record->IpcBuffer != 0)
                PageHeap.Free(record->IpcBuffer);
            Release(record);
        }

        private static void Release(ThreadRecord* record)
        {
            record->Generation++;
            record->State = ThreadRecord.Free;
            Syscalls.FutexWake((uint*)&record->State, 0x7FFF_FFFF, out _);
        }

        private static ThreadRecord* FindFree()
        {
            for (var record = s_first; record != null; record = record->Next)
            {
                if (record->State == ThreadRecord.Free)
                    return record;
            }

            return null;
        }

        // A page of fresh records at the head of the chain; records never move, since threads point at theirs.
        private static bool AddBlock()
        {
            var page = PageHeap.Allocate(1);
            if (page == 0)
                return false;
            var records = (ThreadRecord*)page;
            var count = (int)(PageHeap.PageBytes / (ulong)sizeof(ThreadRecord));
            for (var i = 0; i < count - 1; i++)
                records[i].Next = &records[i + 1];
            records[count - 1].Next = s_first;
            s_first = records;
            return true;
        }
    }

    /// <summary>This image's thread-static storage types (ReadyToRun section 202, ThreadStaticRegion: one MethodTable pointer per type index).</summary>
    internal static unsafe class ThreadStaticTypes
    {
        private const int ThreadStaticRegion = 202;

        private static MethodTable** s_types;

        public static int Count { get; private set; }

        public static void Initialise(byte* readyToRunHeader)
        {
            if (ReadyToRunHeader.TryFindSection(readyToRunHeader, ThreadStaticRegion, out var region, out var length))
            {
                s_types = (MethodTable**)region;
                Count = (int)(length / (uint)sizeof(void*));
            }
        }

        public static MethodTable* Get(int index)
        {
            if (index < 0 || index >= Count)
                RuntimeFailure.Now("no such thread-static type");
            return s_types[index];
        }
    }
}
