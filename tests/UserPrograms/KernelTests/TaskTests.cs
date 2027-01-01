using System;
using System.Threading;
using System.Threading.Tasks;
using DotKernel.Core.Rt;
using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Tests.KernelTests
{
    /// <summary>Tasks (#231): the cases that the host tests run on .NET, many small tasks while garbage is collected, a limit of threads, and how long it takes.</summary>
    internal static class TaskTests
    {
        private const int Producers = 4;
        private const int TasksEach = 25_000;
        private const int SpeedRounds = 20_000;
        private const ulong LongNanoseconds = 2_000_000_000;
        private const int LookMilliseconds = 20;

        private static int s_done;
        private static int s_stop;

        public static int Run()
        {
            s_done = s_stop = 0;
            var watcher = Thread.Start(Watch);
            var ok = Expected.Is("tasks", TaskCheck.Run(), TaskCheck.Expected);
            Volatile.Write(ref s_stop, 1);
            watcher.Join();
            if (ok)
                Debug.Print("tasks: everything ends as on .NET");
            ok &= Many();
            return ok ? 0 : 1;
        }

        // Names a case that takes long: it may be stuck.
        private static void Watch()
        {
            var last = "";
            var due = ulong.MaxValue;
            while (Volatile.Read(ref s_stop) == 0)
            {
                if (last != TaskCheck.Current)
                    due = Clock.MonotonicNanoseconds + LongNanoseconds;
                last = TaskCheck.Current;
                if (Clock.MonotonicNanoseconds > due)
                {
                    Debug.Print("tasks: still in " + last);
                    due = ulong.MaxValue;
                }

                Thread.Sleep(LookMilliseconds);
            }
        }

        // From several threads at once, each waiting for some of its own, while another collects.
        private static bool Many()
        {
            s_done = s_stop = 0;
            var before = Allocation.Statistics().Collections;
            var collector = Thread.Start(() =>
            {
                while (Volatile.Read(ref s_stop) == 0)
                {
                    Allocation.Collect();
                    Thread.Sleep(1);
                }
            });
            var producers = new Thread[Producers];
            for (var i = 0; i < producers.Length; i++)
                producers[i] = Thread.Start(Produce);
            foreach (var producer in producers)
                producer.Join();
            Volatile.Write(ref s_stop, 1);
            collector.Join();
            Debug.Print($"tasks: {s_done} tasks during {Allocation.Statistics().Collections - before} collections");
            var ok = Kernel.Check(s_done == Producers * TasksEach * 2, "tasks: some never ran, or ran twice");
            if (ok)
                Debug.Print("tasks: each of many ran once, and was awaited");
            return ok;
        }

        private static void Produce()
        {
            var tasks = new Task<int>[100];
            for (var round = 0; round < TasksEach / tasks.Length; round++)
            {
                for (var i = 0; i < tasks.Length; i++)
                    tasks[i] = Step(i);
                var sum = 0;
                foreach (var number in Task.WhenAll(tasks).Result)
                    sum += number;
                Kernel.Check(sum == 4950, "tasks: a wrong result");
            }
        }

        private static async Task<int> Step(int number)
        {
            await Task.Run(() => Interlocked.Add(ref s_done, 1));
            Interlocked.Add(ref s_done, 1);
            return number;
        }

        /// <summary>In a process that may have three threads only, and in one that may have none but its own.</summary>
        public static int Few()
        {
            var ok = Expected.Is("tasks-few", FewCases(), "50 5050 inner 12;");
            if (ok)
                Debug.Print("tasks-few: all work was done");
            return ok ? 0 : 1;
        }

        private static string FewCases()
        {
            static int Level(int depth) => depth == 0 ? 0 : Task.Run(() => Level(depth - 1)).Result + 1;
            var text = Level(50).ToString();
            long sum = 0;
            Parallel.For(1, 101, i => Interlocked.Add(ref sum, i));
            text += " " + sum.ToString();
            text += " " + Task.Run(async () =>
            {
                await Task.Yield();
                return await Task.Run(() => "inner");
            }).Result;
            var count = 0;
            var all = new Task[12];
            for (var i = 0; i < all.Length; i++)
                all[i] = Task.Run(() => Interlocked.Add(ref count, 1));
            Task.WaitAll(all);
            return text + " " + count.ToString() + ";";
        }

        /// <summary>Main returns while the pool and a timer are busy: the process ends with Main's code.</summary>
        public static int LeftBehind()
        {
            for (var i = 0; i < 4; i++)
                Task.Run(() => Thread.Sleep(600_000));
            _ = Task.Delay(600_000);
            // Another thread that counts: the process goes on until it has ended.
            Thread.Start(() =>
            {
                Thread.Sleep(50);
                Debug.Print("tasks: the last thread of the program ends");
            });
            return 42;
        }

        /// <summary>Nobody can catch what an async void method throws.</summary>
        public static int AsyncVoid()
        {
            Throw();
            Thread.Sleep(60_000);
            return 1;
        }

        private static async void Throw()
        {
            await Task.Yield();
            throw new InvalidOperationException("tasks: from async void");
        }

        public static int Speed()
        {
            var begun = Clock.MonotonicNanoseconds;
            Awaits().Wait();
            Debug.Print($"tasks-speed: {(Clock.MonotonicNanoseconds - begun) / SpeedRounds} ns for Task.Run and await");
            var alone = Sum(1);
            var together = Sum(-1);
            Debug.Print($"tasks-speed: a loop takes {alone / 1_000_000} ms on one thread, and {together / 1_000_000} ms on {Environment.ProcessorCount} CPUs");
            return 0;
        }

        private static async Task Awaits()
        {
            for (var i = 0; i < SpeedRounds; i++)
                await Task.Run(static () => { });
        }

        private static ulong Sum(int threads)
        {
            var begun = Clock.MonotonicNanoseconds;
            long total = 0;
            Parallel.For(0, 2_000, new ParallelOptions { MaxDegreeOfParallelism = threads }, i =>
            {
                long sum = i;
                for (var j = 0; j < 100_000; j++)
                    sum = sum * 31 + j;
                Interlocked.Add(ref total, sum);
            });
            return Clock.MonotonicNanoseconds - begun;
        }
    }
}
