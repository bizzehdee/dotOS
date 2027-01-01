using System;
using System.Runtime.CompilerServices;
using System.Threading;
using DotOS.Abi;
using DotKernel.Core.Rt;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Tests.KernelTests
{
    /// <summary>
    /// The garbage collector (#43). <c>gc</c> checks that every kind of root keeps its objects through collections and
    /// that unreachable objects are freed; <c>gc-stress</c> runs four allocating threads until the kernel signals the
    /// notification it granted, checking their data and that the heap stays the same size.
    /// </summary>
    internal static unsafe class GcTests
    {
        private const int Garbage = 200_000;
        private const int Workers = 4;
        private const int KeptSlots = 32;
        private const ulong Megabyte = 1024 * 1024;
        private const int ShortBytes = 200 * 1024;          // less than a thread's stack

        private const int ManyThreads = 32;
        private const ulong SmallStack = 64 * 1024;
        private const int SpeedBatch = 1024;
        private const ulong SpeedMilliseconds = 2000;
        private const ulong InterruptedSeconds = 5;
        private const ulong LongestPause = 500_000;

        private static Node s_static;
        private static object[] s_array = new object[2];
        private static object[] s_held;
        private static int s_handoff;
        private static int s_blockedOk;
        private static int s_threadStaticOk;

        [ThreadStatic]
        private static Node t_node;

        // gc-stress's shared state, read by the main thread after the workers are joined.
        private static int s_stop;
        private static int s_failures;
        private static long s_rounds;

        public static int Run()
        {
            var ok = KeepsEveryKindOfRoot();
            ok &= FreesWhatIsUnreachable();
            ok &= FreesLargeObjects();
            if (ok)
                Debug.Print("gc: every kind of root kept its objects, and unreachable small and large objects were freed");
            return ok ? 0 : 1;
        }

        /// <summary>
        /// With little memory (#160): garbage makes room for a page buffer, a thread and that thread's first IPC call, each of which would be
        /// refused without a collection.
        /// </summary>
        public static int RunShort()
        {
            var ok = Kernel.Check(MakesRoom(() =>
            {
                var buffer = PageBuffer.Allocate(ShortBytes / PageBuffer.PageBytes, out var status);
                buffer?.Close();
                return status == Status.Ok;
            }), "gc: garbage left no room for a page buffer");
            ok &= Kernel.Check(MakesRoom(() =>
            {
                var called = false;
                var thread = Thread.Start(() =>
                {
                    // Nobody serves it, so the call fails, but only after the thread has its buffer.
                    var closed = Endpoint.Create(out _);
                    closed.Shut(Status.PeerDied);
                    IpcWriter request = default;
                    called = IpcClient.Call(closed, 0, ref request, out _) is var status && status != Status.Ok && status != Status.QuotaExceeded;
                    closed.Close();
                });
                thread?.Join();
                return called;
            }), "gc: garbage left no room for a thread");
            if (ok)
                Debug.Print("gc: garbage made room for a page buffer and a thread");
            return ok ? 0 : 1;
        }

        // Drops arrays when what is left besides them is too little for `use`.
        private static bool MakesRoom(Func<bool> use)
        {
            Allocation.Collect();
            CurrentProcess.MemoryLeft(out var left);
            Drop(left);
            var collections = Allocation.Statistics().Collections;
            CurrentProcess.MemoryLeft(out left);
            var isShort = Kernel.Check(left < ShortBytes, "gc: the arrays did not use the memory up");
            var isUsed = use();
            return isShort && isUsed && Kernel.Check(Allocation.Statistics().Collections > collections, "gc: there was no collection");
        }

        // In a method of its own, so that nothing on the stack keeps them.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Drop(ulong left)
        {
            for (; left > ShortBytes; CurrentProcess.MemoryLeft(out left))
                s_array[0] = new byte[ShortBytes / 2];
            s_array[0] = null;
        }

        // A list held only by a thread blocked in the kernel (in its registers or on its stack), one held by a static, one
        // by an array whose base is a static, and one by a thread static, all survive collections and the garbage made in
        // between, which reuses whatever a wrong collection freed.
        private static bool KeepsEveryKindOfRoot()
        {
            var before = Allocation.Statistics().Collections;
            s_static = Chain(100, 1);
            s_array[1] = Chain(100, 2);
            var blocked = Thread.Start(HoldWhileBlocked);
            var statics = Thread.Start(HoldInThreadStatic);
            while (Volatile.Read(ref s_handoff) < 2)
                Syscalls.Yield();

            for (var round = 0; round < 3; round++)
            {
                Allocation.Collect();
                MakeGarbage(round);
            }

            Volatile.Write(ref s_handoff, 3);
            fixed (int* word = &s_handoff)
                Syscalls.FutexWake((uint*)word, 2, out _);
            blocked?.Join();
            statics?.Join();

            var ok = Kernel.Check(blocked != null && statics != null, "gc: a thread did not start");
            ok &= Kernel.Check(Allocation.Statistics().Collections >= before + 3, "gc: the collections did not run");
            ok &= Kernel.Check(Sum(s_static) == Expected(100, 1), "gc: a list held by a static was freed");
            ok &= Kernel.Check(Sum((Node)s_array[1]) == Expected(100, 2), "gc: a list held by a static array was freed");
            ok &= Kernel.Check(s_blockedOk == 1, "gc: a list held only by a blocked thread was freed");
            ok &= Kernel.Check(s_threadStaticOk == 1, "gc: a list held by a thread static was freed");
            return ok;
        }

        private static void HoldWhileBlocked()
        {
            var mine = Chain(200, 3);
            Interlocked.Add(ref s_handoff, 1);
            fixed (int* word = &s_handoff)
            {
                while (Volatile.Read(ref s_handoff) != 3)
                    Syscalls.FutexWait((uint*)word, (uint)Volatile.Read(ref s_handoff), 0);
            }

            s_blockedOk = Sum(mine) == Expected(200, 3) ? 1 : 0;
        }

        private static void HoldInThreadStatic()
        {
            t_node = Chain(150, 4);
            Interlocked.Add(ref s_handoff, 1);
            while (Volatile.Read(ref s_handoff) != 3)
                Thread.Sleep(1);
            s_threadStaticOk = Sum(t_node) == Expected(150, 4) ? 1 : 0;
        }

        // 16 MiB held (each node 32 bytes and its array slot 8), then dropped: live bytes must fall back by nearly all of
        // it, and the freed blocks be reused rather than the heap growing.
        private static bool FreesWhatIsUnreachable()
        {
            Allocation.Collect();
            var start = Allocation.Statistics();
            Hold(16 * Megabyte / 40);
            Allocation.Collect();
            var held = Allocation.Statistics();
            s_held = null;
            Allocation.Collect();
            var dropped = Allocation.Statistics();
            Hold(16 * Megabyte / 40);
            s_held = null;
            Allocation.Collect();
            var again = Allocation.Statistics();

            var ok = Kernel.Check(held.LiveBytes >= start.LiveBytes + 15 * Megabyte, "gc: held objects were not counted live");
            ok &= Kernel.Check(dropped.LiveBytes <= start.LiveBytes + Megabyte, "gc: dropped objects stayed live");
            ok &= Kernel.Check(again.CommittedBytes <= held.CommittedBytes + Megabyte, "gc: freed blocks were not reused");
            if (!ok)
            {
                Kernel.PrintHex("gc: live at start", start.LiveBytes);
                Kernel.PrintHex("gc: live held", held.LiveBytes);
                Kernel.PrintHex("gc: live dropped", dropped.LiveBytes);
                Kernel.PrintHex("gc: committed held", held.CommittedBytes);
                Kernel.PrintHex("gc: committed again", again.CommittedBytes);
            }

            return ok;
        }

        // Large objects get pages of their own; dropped, they go back to the page heap.
        private static bool FreesLargeObjects()
        {
            Allocation.Collect();
            var pagesBefore = PageHeap.Count;
            var committedBefore = Allocation.Statistics().CommittedBytes;
            HoldLarge();
            var ok = Kernel.Check(PageHeap.Count >= pagesBefore + 3, "gc: large objects did not get pages of their own");
            ok &= Kernel.Check(LargeHeld(), "gc: a large object lost its contents");
            var pagesHeld = PageHeap.Count;
            var committedHeld = Allocation.Statistics().CommittedBytes;
            s_held = null;
            Allocation.Collect();
            ok &= Kernel.Check(PageHeap.Count == pagesBefore, "gc: dropped large objects kept their pages");
            ok &= Kernel.Check(Allocation.Statistics().CommittedBytes == committedBefore, "gc: dropped large objects stayed committed");
            if (!ok)
            {
                Kernel.PrintHex("gc: page allocations before", (ulong)pagesBefore);
                Kernel.PrintHex("gc: page allocations held", (ulong)pagesHeld);
                Kernel.PrintHex("gc: page allocations after", (ulong)PageHeap.Count);
                Kernel.PrintHex("gc: committed before", committedBefore);
                Kernel.PrintHex("gc: committed held", committedHeld);
                Kernel.PrintHex("gc: committed after", Allocation.Statistics().CommittedBytes);
            }

            return ok;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HoldLarge()
        {
            s_held = new object[3];
            for (var i = 0; i < 3; i++)
            {
                var values = new long[131072];
                for (var j = 0; j < values.Length; j++)
                    values[j] = 3;
                s_held[i] = values;
            }

            s_held[0] = Fill(new long[131072], 3);
        }

        // In a frame of its own, so no address of the arrays is left in the caller's frame, which the collector scans
        // conservatively.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool LargeHeld() => Sum((long[])s_held[0]) == 3 * 131072L && ((long[])s_held[2])[131071] == 3;

        private static long[] Fill(long[] values, long value)
        {
            for (var i = 0; i < values.Length; i++)
                values[i] = value;
            return values;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hold(ulong count)
        {
            s_held = new object[count];
            for (ulong i = 0; i < count; i++)
                s_held[i] = new Node(null, (long)i);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void MakeGarbage(int round)
        {
            for (var i = 0; i < Garbage; i++)
            {
                var node = new Node(null, -1 - round);
                if (node.Value != -1 - round)
                    s_failures++;
            }
        }

        /// <summary>
        /// Threads that do little but allocate small objects, while the main thread collects again and again (#230): they are stopped in the middle of
        /// <c>new</c> often. A new array has to be empty, and nobody else may write into it.
        /// </summary>
        public static int Interrupted()
        {
            s_stop = 0;
            var threads = new Thread[Workers - 1];
            for (var i = 0; i < threads.Length; i++)
            {
                var number = i + 1;
                threads[i] = Thread.Start(() => MakeStamped(number));
            }

            var before = Allocation.Statistics().Collections;
            var until = Clock.MonotonicNanoseconds + InterruptedSeconds * 1_000_000_000UL;
            for (ulong pause = 0; Clock.MonotonicNanoseconds < until; pause = (pause + 7_000) % LongestPause)
            {
                Allocation.Collect();
                // The others run this long, always a little differently, so that they are stopped everywhere.
                var resumed = Clock.MonotonicNanoseconds;
                while (Clock.MonotonicNanoseconds - resumed < pause)
                {
                }
            }

            Volatile.Write(ref s_stop, 1);
            var ok = true;
            foreach (var thread in threads)
            {
                ok &= Kernel.Check(thread != null, "gc-interrupted: a thread did not start");
                thread?.Join();
            }

            Kernel.PrintHex("gc-interrupted: collections", Allocation.Statistics().Collections - before);
            Kernel.PrintHex("gc-interrupted: arrays", (ulong)s_rounds);
            ok &= Kernel.Check(s_failures == 0, "gc-interrupted: an array was not empty, or somebody wrote into it");
            ok &= Kernel.Check(s_rounds > 10_000 && Allocation.Statistics().Collections - before > 100, "gc-interrupted: too little happened");
            if (ok)
                Debug.Print("gc-interrupted: every array was empty at first and then kept what was in it");
            return ok ? 0 : 1;
        }

        private static void MakeStamped(int number)
        {
            var kept = new int[64][];
            var random = (ulong)number * 0x9E37_79B9_7F4A_7C15;
            var made = 0;
            while (Volatile.Read(ref s_stop) == 0)
            {
                random = Next(random);
                var slot = (int)(random & 63);
                var old = kept[slot];
                if (old != null && !IsAll(old, old[0]) || old != null && (old[0] >> 24) != number)
                    Interlocked.Add(ref s_failures, 1);
                var fresh = new int[1 + (int)((random >> 32) % 250)];
                if (!IsAll(fresh, 0))
                    Interlocked.Add(ref s_failures, 1);
                var stamp = number << 24 | (++made & 0xFF_FFFF);
                for (var i = 0; i < fresh.Length; i++)
                    fresh[i] = stamp;
                kept[slot] = fresh;
            }

            Interlocked.Add(ref s_rounds, made);
        }

        private static bool IsAll(int[] values, int value)
        {
            for (var i = 0; i < values.Length; i++)
            {
                if (values[i] != value)
                    return false;
            }

            return true;
        }

        /// <summary>32 threads in a program with 16 MiB (#230), each with objects of every size, all there at once; what they did not use is free after them.</summary>
        public static int Many()
        {
            var ok = true;
            ulong leftAfterFirst = 0;
            for (var round = 0; round < 3; round++)
            {
                s_handoff = 0;
                var threads = new Thread[ManyThreads];
                for (var i = 0; i < ManyThreads; i++)
                    threads[i] = Thread.Start(MakeEverySize, SmallStack);
                while (Volatile.Read(ref s_handoff) < ManyThreads)
                    Thread.Sleep(1);
                Volatile.Write(ref s_handoff, int.MaxValue);
                foreach (var thread in threads)
                {
                    ok &= Kernel.Check(thread != null, "gc-many: a thread did not start");
                    thread?.Join();
                }

                Allocation.Collect();
                CurrentProcess.MemoryLeft(out var left);
                if (round == 0)
                    leftAfterFirst = left;
                else
                    ok &= Kernel.Check(left + Megabyte / 2 >= leftAfterFirst, "gc-many: memory was lost with the threads");
            }

            if (ok)
                Debug.Print("gc-many: 32 threads found room in 16 MiB, and left nothing behind");
            return ok ? 0 : 1;
        }

        private static void MakeEverySize()
        {
            var kept = new object[32];
            for (var i = 0; i < kept.Length; i++)
                kept[i] = new byte[(i + 1) * 32 - 24];
            Interlocked.Add(ref s_handoff, 1);
            while (Volatile.Read(ref s_handoff) != int.MaxValue)
                Thread.Sleep(1);
            if (((byte[])kept[31]).Length != 1000)
                Interlocked.Add(ref s_failures, 1);
        }

        /// <summary>
        /// How many small objects 1, 2, 4 and 8 threads make in a second (#230). Only a measurement: the machine decides the numbers.
        /// </summary>
        public static int Speed()
        {
            Debug.Print("gc-speed: " + Environment.ProcessorCount.ToString() + " CPUs");
            for (var count = 1; count <= 8; count *= 2)
            {
                Volatile.Write(ref s_stop, 0);
                Volatile.Write(ref s_rounds, 0);
                var threads = new Thread[count];
                for (var i = 0; i < count; i++)
                    threads[i] = Thread.Start(MakeNodes);
                var begun = Clock.MonotonicNanoseconds;
                var before = Volatile.Read(ref s_rounds);
                Thread.Sleep(SpeedMilliseconds);
                var made = (ulong)(Volatile.Read(ref s_rounds) - before);
                var milliseconds = (Clock.MonotonicNanoseconds - begun) / 1_000_000;
                Volatile.Write(ref s_stop, 1);
                foreach (var thread in threads)
                {
                    if (!Kernel.Check(thread != null, "gc-speed: a thread did not start"))
                        return 1;
                    thread.Join();
                }

                Debug.Print("gc-speed: " + count.ToString() + " threads made " + (made / milliseconds).ToString() + " objects in a millisecond");
            }

            return 0;
        }

        private static void MakeNodes()
        {
            var kept = new Node[16];
            while (Volatile.Read(ref s_stop) == 0)
            {
                for (var i = 0; i < SpeedBatch; i++)
                    kept[i & 15] = new Node(null, i);
                Interlocked.Add(ref s_rounds, SpeedBatch);
            }
        }

        // gc-stress: four threads allocate until the kernel's stop arrives; the main thread watches the heap.
        public static int Stress()
        {
            var stop = Kernel.InitialHandle(3);
            var threads = new Thread[Workers];
            for (var i = 0; i < Workers; i++)
            {
                var seed = i + 1;
                threads[i] = Thread.Start(() => Work(seed));
            }

            // The committed size after each collection, by collection number: the first and second halves' peaks.
            var samples = (ulong*)PageHeap.Allocate(64);
            const int sampleCapacity = 64 * 4096 / 8;
            var sampleCount = 0;
            ulong lastCollections = 0;
            while (Syscalls.NotifyWait(stop, 1, out _) == Status.WouldBlock)
            {
                Thread.Sleep(20);
                var statistics = Allocation.Statistics();
                if (statistics.Collections != lastCollections && sampleCount < sampleCapacity && samples != null)
                {
                    samples[sampleCount++] = statistics.CommittedBytes;
                    lastCollections = statistics.Collections;
                }
            }

            Volatile.Write(ref s_stop, 1);
            for (var i = 0; i < Workers; i++)
                threads[i]?.Join();

            var final = Allocation.Statistics();
            ulong firstPeak = 0, secondPeak = 0;
            for (var i = 0; i < sampleCount; i++)
            {
                if (i < sampleCount / 2)
                    firstPeak = samples[i] > firstPeak ? samples[i] : firstPeak;
                else
                    secondPeak = samples[i] > secondPeak ? samples[i] : secondPeak;
            }

            Kernel.PrintHex("gc-stress: collections", final.Collections);
            Kernel.PrintHex("gc-stress: rounds", (ulong)Volatile.Read(ref s_rounds));
            Kernel.PrintHex("gc-stress: first-half peak committed", firstPeak);
            Kernel.PrintHex("gc-stress: second-half peak committed", secondPeak);
            var ok = Kernel.Check(threads[0] != null && threads[1] != null && threads[2] != null && threads[3] != null, "gc-stress: a worker did not start");
            ok &= Kernel.Check(s_failures == 0, "gc-stress: a structure lost its contents");
            ok &= Kernel.Check(final.Collections > 10, "gc-stress: too few collections ran");
            ok &= Kernel.Check(secondPeak <= firstPeak + firstPeak / 2 + 256 * 1024, "gc-stress: the heap kept growing");
            if (ok)
                Debug.Print("gc-stress: every structure held, and the heap stayed the same size");
            return ok ? 0 : 1;
        }

        // One worker: short-lived lists, a ring of kept trees replaced one at a time and checked, arrays of references and
        // of structs holding references, strings, and now and then a large array.
        private static void Work(int seed)
        {
            var random = (ulong)seed * 0x9E37_79B9_7F4A_7C15;
            var kept = new Tree[KeptSlots];
            var keptSums = new long[KeptSlots];
            long round = 0;
            while (Volatile.Read(ref s_stop) == 0)
            {
                random = Next(random);
                var slot = (int)(random % KeptSlots);
                if (kept[slot] != null && TreeSum(kept[slot]) != keptSums[slot])
                    Interlocked.Add(ref s_failures, 1);
                var depth = 4 + (int)(random >> 40) % 5;
                kept[slot] = Build(depth, (long)round);
                keptSums[slot] = TreeSum(kept[slot]);

                if (Sum(Chain(500, round)) != Expected(500, round))
                    Interlocked.Add(ref s_failures, 1);

                var boxes = new object[64];
                for (var i = 0; i < boxes.Length; i++)
                    boxes[i] = new Node(null, i + round);
                var pairs = new Pair[32];
                for (var i = 0; i < pairs.Length; i++)
                    pairs[i] = new Pair { Number = i, Item = boxes[i], Other = i * 2 };
                for (var i = 0; i < pairs.Length; i++)
                {
                    if (((Node)pairs[i].Item).Value != i + round || pairs[i].Other != i * 2)
                        Interlocked.Add(ref s_failures, 1);
                }

                var text = new string((char)('a' + seed), 40);
                if (text.Length != 40 || text[39] != (char)('a' + seed))
                    Interlocked.Add(ref s_failures, 1);

                if ((round & 63) == 0)
                {
                    var large = new long[4096];
                    large[4095] = round;
                    if (large[4095] != round || large[0] != 0)
                        Interlocked.Add(ref s_failures, 1);
                }

                round++;
                Interlocked.Add(ref s_rounds, 1);
            }
        }

        private static ulong Next(ulong x)
        {
            x ^= x << 13;
            x ^= x >> 7;
            x ^= x << 17;
            return x;
        }

        private static Tree Build(int depth, long value) =>
            depth == 0 ? null : new Tree(Build(depth - 1, value * 2), Build(depth - 1, value * 2 + 1), value);

        private static long TreeSum(Tree tree) => tree == null ? 0 : tree.Value + TreeSum(tree.Left) + TreeSum(tree.Right);

        private static Node Chain(int length, long seed)
        {
            Node head = null;
            for (var i = 0; i < length; i++)
                head = new Node(head, seed + i);
            return head;
        }

        private static long Sum(Node node)
        {
            long sum = 0;
            for (; node != null; node = node.Next)
                sum += node.Value;
            return sum;
        }

        private static long Sum(long[] values)
        {
            long sum = 0;
            for (var i = 0; i < values.Length; i++)
                sum += values[i];
            return sum;
        }

        private static long Expected(int length, long seed) => length * seed + (long)length * (length - 1) / 2;

        private sealed class Node
        {
            public Node(Node next, long value)
            {
                Next = next;
                Value = value;
            }

            public Node Next { get; }

            public long Value { get; }
        }

        private sealed class Tree
        {
            public Tree(Tree left, Tree right, long value)
            {
                Left = left;
                Right = right;
                Value = value;
            }

            public Tree Left { get; }

            public Tree Right { get; }

            public long Value { get; }
        }

        // A struct with a reference between two numbers: an array of them has the repeating (negative) GCDesc.
        private struct Pair
        {
            public long Number;
            public object Item;
            public long Other;
        }
    }
}
