using System;
using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Tests.KernelTests
{
    /// <summary>
    /// The user runtime (#42): Main's arguments, the page heap, threads with thread statics, joining, the futex lock and
    /// sleeping. <c>runtime-overflow</c> overflows a thread's stack, which must hit its guard page and kill the process.
    /// </summary>
    internal static unsafe class RuntimeTests
    {
        private const int Workers = 4;
        private const int LockRounds = 10_000;
        private const long LongestWait = 200_000_000;           // a few ms when the host is quiet; 300 to 430 ms without a turn

        [ThreadStatic]
        private static int t_counter;

        [ThreadStatic]
        private static Box t_box;

        private static int[] s_counted;
        private static int[] s_boxed;
        private static Lock s_lock;
        private static int s_shared;
        private static int s_constructed;
        private static int[] s_order;
        private static int s_woken;
        private static uint s_word;
        private static int s_stop;

        public static int Run(string[] args)
        {
            var ok = Kernel.Check(args.Length == 3 && Same(args[0], "runtime") && Same(args[1], "alpha") && Same(args[2], "beta"),
                "runtime: Main's arguments are not runtime, alpha, beta");
            ok &= Heap();
            ok &= ThreadStatics();
            ok &= ThreadStaticsBesideAConstructor();
            ok &= ConstructorsAmongThreads();
            ok &= FutexesWakeInOrder();
            ok &= NobodyWaitsLongForALock();
            ok &= JoinGivesBack();
            ok &= LockCounts();
            Thread.Sleep(10);
            ok &= LongLines();
            if (ok)
                Debug.Print("runtime: arguments, heap, thread statics, join, lock and sleep work");
            return ok ? 0 : 1;
        }

        // The longest lines there are, from four threads at once (#172). The host looks at whether each arrived whole.
        private static bool LongLines()
        {
            const int threads = 4;
            const int linesEach = 10;
            const int longest = 512;
            var started = new Thread[threads];
            for (var i = 0; i < threads; i++)
            {
                var text = new string((char)('a' + i), longest);
                started[i] = Thread.Start(() =>
                {
                    for (var line = 0; line < linesEach; line++)
                        Debug.Print(text);
                });
            }

            var ok = true;
            foreach (var thread in started)
            {
                ok &= Kernel.Check(thread != null, "runtime: a thread that prints did not start");
                thread?.Join();
            }

            return ok;
        }

        public static int Overflow()
        {
            var thread = Thread.Start(() => Deep(0));
            thread?.Join();
            Debug.Print("runtime-overflow: the thread came back");
            return 1;
        }

        private static int Deep(int depth) => Deep(depth + 1) + depth;

        private static bool Heap()
        {
            var before = PageHeap.Count;
            var one = PageHeap.Allocate(1);
            var many = PageHeap.Allocate(300);
            var large = PageHeap.Allocate(768);
            var ok = Kernel.Check(one != 0 && many != 0 && large != 0, "runtime: a heap allocation failed");
            ok &= Kernel.Check(Inside(one, 1) && Inside(many, 300) && Inside(large, 768), "runtime: an allocation is outside the runtime window");
            ok &= Kernel.Check(Apart(one, 1, many, 300) && Apart(one, 1, large, 768) && Apart(many, 300, large, 768), "runtime: allocations overlap");
            ok &= Kernel.Check(ZeroedAndWritable(one, 1) && ZeroedAndWritable(many, 300) && ZeroedAndWritable(large, 768),
                "runtime: fresh heap pages are not zero or not writable");
            ok &= Kernel.Check(PageHeap.Count == before + 3, "runtime: the heap does not count its allocations");
            ok &= Kernel.Check(!PageHeap.Free(one + 8) && !PageHeap.Free(0), "runtime: freeing an address the heap did not give succeeded");
            ok &= Kernel.Check(PageHeap.Free(one) && PageHeap.Free(many) && PageHeap.Free(large), "runtime: freeing an allocation failed");
            ok &= Kernel.Check(PageHeap.Count == before, "runtime: freed allocations are still counted");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.DebugPrint, out _, many, 1) == Status.InvalidAddress, "runtime: freed pages are still mapped");

            var again = PageHeap.Allocate(300);
            ok &= Kernel.Check(again != 0 && ZeroedAndWritable(again, 300) && PageHeap.Free(again), "runtime: reused pages are not fresh");
            return ok;
        }

        private static bool ThreadStatics()
        {
            s_counted = new int[Workers];
            s_boxed = new int[Workers];
            t_counter = 7;
            t_box = new Box(-1);
            var threads = new Thread[Workers];
            for (var i = 0; i < Workers; i++)
            {
                var index = i;
                threads[i] = Thread.Start(() => CountOwn(index));
            }

            var ok = true;
            for (var i = 0; i < Workers; i++)
            {
                ok &= Kernel.Check(threads[i] != null, "runtime: a thread did not start");
                threads[i]?.Join();
            }

            for (var i = 0; i < Workers; i++)
                ok &= Kernel.Check(s_counted[i] == (i + 1) * 1000 && s_boxed[i] == i, "runtime: a thread saw another's thread statics");
            ok &= Kernel.Check(t_counter == 7 && t_box != null && t_box.Value == -1, "runtime: the main thread's thread statics changed");
            return ok;
        }

        // On riscv64 the compiler reaches these fields by another way than others (#249).
        private static bool ThreadStaticsBesideAConstructor()
        {
            var seen = 0;
            Constructed.t_own = 5;
            Thread.Start(() => seen = Constructed.t_own++ + Constructed.s_all.Length).Join();
            return Kernel.Check(seen == Workers && Constructed.t_own == 5, "runtime: a thread static of a class with a static constructor is wrong");
        }

        private static class Constructed
        {
            [ThreadStatic]
            public static int t_own;

            public static readonly int[] s_all;

            // Nothing that the compiler could do in advance.
            static Constructed() => s_all = new int[s_counted.Length];
        }

        // Another thread waits until a class is ready (#250), unless it would wait for itself.
        private static bool ConstructorsAmongThreads()
        {
            var whole = 0;
            Together(_ => System.Threading.Interlocked.Add(ref whole, Slow.s_value));
            var ok = Kernel.Check(whole == Workers * 9 && s_constructed == 1, "runtime: a thread saw a class before its static constructor had ended");

            // Each needs the other one's class: one of them sees it half made, and both end.
            Together(index => _ = index % 2 == 0 ? First.s_value : Second.s_value);
            ok &= Kernel.Check(First.s_value + Second.s_value is 4 or 5, "runtime: two classes that need each other are wrong");

            var failed = 0;
            Together(_ =>
            {
                try
                {
                    System.Threading.Interlocked.Add(ref failed, Failing.s_value);
                }
                catch (TypeInitializationException)
                {
                    System.Threading.Interlocked.Add(ref failed, 1);
                }
            });
            return ok & Kernel.Check(failed == Workers, "runtime: a class whose static constructor failed was used");
        }

        // Who came first is woken first (#232).
        private static bool FutexesWakeInOrder()
        {
            s_order = new int[Workers];
            s_woken = 0;
            s_word = 0;
            var threads = new Thread[Workers];
            for (var i = 0; i < Workers; i++)
            {
                var index = i;
                threads[i] = Thread.Start(() =>
                {
                    fixed (uint* word = &s_word)
                        Syscalls.FutexWait(word, 0, 0);
                    s_order[System.Threading.Interlocked.Add(ref s_woken, 1) - 1] = index;
                });
                Thread.Sleep(20);
            }

            var ok = true;
            for (var i = 0; i < Workers; i++)
            {
                fixed (uint* word = &s_word)
                    Syscalls.FutexWake(word, 1, out _);
                Thread.Sleep(20);
                ok &= System.Threading.Volatile.Read(ref s_woken) == i + 1 && s_order[i] == i;
            }

            foreach (var thread in threads)
                thread.Join();
            return Kernel.Check(ok, "runtime: a futex woke another thread than the one that came first");
        }

        // Each wants it again at once. How long the unluckiest waits, and how evenly they get it (#232).
        private static bool NobodyWaitsLongForALock()
        {
            s_stop = 0;
            var longest = new long[Workers];
            var times = new int[Workers];
            var threads = new Thread[Workers];
            for (var i = 0; i < Workers; i++)
            {
                var index = i;
                threads[i] = Thread.Start(() =>
                {
                    while (System.Threading.Volatile.Read(ref s_stop) == 0)
                    {
                        var since = Clock.MonotonicNanoseconds;
                        s_lock.Enter();
                        var now = Clock.MonotonicNanoseconds;
                        longest[index] = Math.Max(longest[index], (long)(now - since));
                        times[index]++;
                        while (Clock.MonotonicNanoseconds - now < 50_000)
                        {
                        }

                        s_lock.Exit();
                    }
                });
            }

            Thread.Sleep(2000);
            System.Threading.Volatile.Write(ref s_stop, 1);
            foreach (var thread in threads)
                thread.Join();
            long worst = 0;
            foreach (var wait in longest)
                worst = Math.Max(worst, wait);
            Debug.Print($"runtime: four threads had a lock {times[0]}, {times[1]}, {times[2]} and {times[3]} times, and waited {worst / 1000} us at most");
            return Kernel.Check(worst < LongestWait, "runtime: a thread was kept out of a lock that others took again and again");
        }

        private static void Together(Action<int> what)
        {
            var threads = new Thread[Workers];
            for (var i = 0; i < Workers; i++)
            {
                var index = i;
                threads[i] = Thread.Start(() => what(index));
            }

            foreach (var thread in threads)
                thread.Join();
        }

        private static class Slow
        {
            public static readonly int s_value;

            static Slow()
            {
                Thread.Sleep(20);
                s_value = 9;
                s_constructed++;
            }
        }

        private static class First
        {
            public static readonly int s_value;

            static First()
            {
                Thread.Sleep(20);
                s_value = 1 + Second.s_value;
            }
        }

        private static class Second
        {
            public static readonly int s_value;

            static Second()
            {
                Thread.Sleep(20);
                s_value = 2 + First.s_value;
            }
        }

        private static class Failing
        {
            public static readonly int s_value;

            static Failing()
            {
                Thread.Sleep(20);
                s_value = 100;
                throw new InvalidOperationException();
            }
        }

        private static void CountOwn(int index)
        {
            t_box = new Box(index);
            for (var i = 0; i < (index + 1) * 1000; i++)
            {
                t_counter++;
                if ((i & 63) == 0)
                    Syscalls.Yield();
            }

            s_counted[index] = t_counter;
            s_boxed[index] = t_box.Value;
        }

        // 50 threads started and joined one after another give back every page-heap allocation and all the memory their
        // stacks were charged.
        private static bool JoinGivesBack()
        {
            var before = PageHeap.Count;
            // Threads joined earlier are refunded by the kernel's reaper a little after they exit: settle first.
            var usedBefore = SettledMemoryUsed();
            var ok = true;
            for (var i = 0; i < 50; i++)
            {
                var thread = Thread.Start(() => t_counter = 1);
                ok &= Kernel.Check(thread != null, "runtime: a short thread did not start");
                thread?.Join();
            }

            ok &= Kernel.Check(PageHeap.Count == before, "runtime: joined threads kept heap allocations");
            if (!Kernel.Check(SettledMemoryUsed() == usedBefore, "runtime: joined threads kept memory charged"))
            {
                Kernel.PrintHex("runtime: charged before", usedBefore);
                Kernel.PrintHex("runtime: charged after", MemoryUsed());
                ok = false;
            }
            return ok;
        }

        private static bool LockCounts()
        {
            var threads = new Thread[Workers];
            for (var i = 0; i < Workers; i++)
                threads[i] = Thread.Start(AddUnderLock);
            for (var i = 0; i < Workers; i++)
                threads[i]?.Join();
            return Kernel.Check(s_shared == Workers * LockRounds, "runtime: the lock let increments race");
        }

        private static void AddUnderLock()
        {
            for (var i = 0; i < LockRounds; i++)
            {
                s_lock.Enter();
                var value = s_shared;
                if ((i & 255) == 0)
                    Syscalls.Yield();
                s_shared = value + 1;
                s_lock.Exit();
            }
        }

        // The charge once it has stayed the same across 20 ms, so no exited thread's refund is still on its way.
        private static ulong SettledMemoryUsed()
        {
            var used = MemoryUsed();
            for (var tries = 0; tries < 200; tries++)
            {
                Thread.Sleep(20);
                var now = MemoryUsed();
                if (now == used)
                    return now;
                used = now;
            }

            return used;
        }

        private static ulong MemoryUsed()
        {
            QuotaInfo info;
            return Syscalls.QuotaGet(0, &info) == Status.Ok ? info.MemoryUsed : ~0UL;
        }

        private static bool Inside(ulong address, ulong pages) =>
            address >= PageHeap.WindowLow && address + pages * PageHeap.PageBytes <= PageHeap.WindowHigh;

        private static bool Apart(ulong a, ulong aPages, ulong b, ulong bPages) =>
            a + aPages * PageHeap.PageBytes <= b || b + bPages * PageHeap.PageBytes <= a;

        private static bool ZeroedAndWritable(ulong address, ulong pages)
        {
            for (ulong page = 0; page < pages; page++)
            {
                var words = (ulong*)(address + page * PageHeap.PageBytes);
                for (var i = 0; i < 512; i += 61)
                {
                    if (words[i] != 0)
                        return false;
                    words[i] = page + 1;
                    if (words[i] != page + 1)
                        return false;
                }
            }

            return true;
        }

        private static bool Same(string a, string b)
        {
            if (a.Length != b.Length)
                return false;
            for (var i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                    return false;
            }

            return true;
        }

        private sealed class Box
        {
            public Box(int value) => Value = value;

            public int Value { get; }
        }
    }
}
