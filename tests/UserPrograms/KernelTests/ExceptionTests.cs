using System.Runtime.CompilerServices;
using System.Threading;
using System;
using DotKernel.Core.Rt;
using DotOS.Abi;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Tests.KernelTests
{
    /// <summary>Exceptions (#120): the cases that the host tests run on .NET, alone and on many threads while garbage is collected, and what nobody catches.</summary>
    internal static class ExceptionTests
    {
        private const int Workers = 4;
        private const int Seconds = 3;
        private const int SpeedRounds = 2000;

        private static int s_stop;
        private static int s_rounds;
        private static int s_failures;
        private static int s_sum;

        public static int Run()
        {
            var ok = IsExpected(ExceptionCheck.Run());
            ok &= Kernel.Check(ExceptionCheck.SawCause, "exceptions: a static constructor failed without a cause");
            if (ok)
                Debug.Print("exceptions: everything happens in the order that .NET has");
            ok &= WhileCollecting();
            Speed();
            return ok ? 0 : 1;
        }

        // Says which line is the first that is another.
        private static bool IsExpected(string text)
        {
            var found = text.AsSpan();
            var expected = ExceptionCheck.Expected.AsSpan();
            while (found.Length != 0 || expected.Length != 0)
            {
                var line = NextLine(ref found);
                var right = NextLine(ref expected);
                if (!line.SequenceEqual(right))
                {
                    Debug.Print("exceptions: is        " + new string(line));
                    Debug.Print("exceptions: should be " + new string(right));
                    return false;
                }
            }

            return true;
        }

        private static ReadOnlySpan<char> NextLine(ref ReadOnlySpan<char> text)
        {
            var end = 0;
            while (end < text.Length && text[end] != '\n')
                end++;
            var line = text.Slice(0, end);
            text = text.Slice(end < text.Length ? end + 1 : end);
            return line;
        }

        // An exception on its way is known only from the stacks of the dispatcher: a collection at any moment has to find it there.
        private static bool WhileCollecting()
        {
            var before = Allocation.Statistics().Collections;
            var threads = new Thread[Workers - 1];
            for (var i = 0; i < threads.Length; i++)
                threads[i] = Thread.Start(Repeat);
            var until = Clock.MonotonicNanoseconds + Seconds * 1_000_000_000UL;
            for (ulong pause = 0; Clock.MonotonicNanoseconds < until; pause = (pause + 7_000) % 300_000)
            {
                Allocation.Collect();
                var resumed = Clock.MonotonicNanoseconds;
                while (Clock.MonotonicNanoseconds - resumed < pause)
                {
                }
            }

            Volatile.Write(ref s_stop, 1);
            foreach (var thread in threads)
                thread?.Join();
            Debug.Print($"exceptions: {s_rounds} rounds during {Allocation.Statistics().Collections - before} collections");
            var ok = Kernel.Check(s_failures == 0 && s_rounds >= Workers - 1, "exceptions: another order while garbage is collected");
            if (ok)
                Debug.Print("exceptions: and also on many threads while garbage is collected");
            return ok;
        }

        private static void Repeat()
        {
            while (Volatile.Read(ref s_stop) == 0)
            {
                if (!IsExpected(ExceptionCheck.Run()))
                    Interlocked.Add(ref s_failures, 1);
                Interlocked.Add(ref s_rounds, 1);
            }
        }

        private static void Speed()
        {
            for (var depth = 1; depth <= 100; depth *= 10)
            {
                var begun = Clock.MonotonicNanoseconds;
                for (var i = 0; i < SpeedRounds; i++)
                {
                    try
                    {
                        s_sum += Down(depth);
                    }
                    catch (InvalidOperationException)
                    {
                        s_sum++;
                    }
                }

                Debug.Print($"exceptions: {(Clock.MonotonicNanoseconds - begun) / SpeedRounds} ns to throw and catch {depth} calls up");
            }
        }

        private static int Down(int depth) => depth == 1 ? throw new InvalidOperationException("speed") : Down(depth - 1) + 1;

        private sealed class Own : Exception
        {
            private readonly bool _fails;

            public Own(bool fails)
            {
                _fails = fails;
            }

            public override string Message => _fails ? throw new InvalidOperationException("in Message") : "exceptions: nobody catches this";
        }

        // Nobody catches it: the process ends with 255, before any finally runs.
        public static int Unhandled(string how)
        {
            if (how == "on-a-thread")
            {
                Thread.Start(() => ThrowOwn(false)).Join();
                Thread.Sleep(60_000);
                return 1;
            }

            try
            {
                if (how == "out-of-memory")
                {
                    var kept = new object[1_000_000];
                    for (var i = 0; i < kept.Length; i++)
                        kept[i] = new byte[1_000_000];
                }

                ThrowOwn(how == "without-message");
            }
            finally
            {
                Debug.Print("exceptions: a finally ran although nobody catches it");
            }

            return 1;
        }

        private static void ThrowOwn(bool fails) => throw new Own(fails);

        // In a frame of its own: the collector takes every word of a living frame for a reference, so that what this keeps would stay.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Fill()
        {
            var kept = new object[100_000];
            for (var i = 0; i < kept.Length; i++)
                kept[i] = new byte[500_000];
            return kept.Length;
        }

        // Running out of memory can be caught, and then there is room again.
        public static int OutOfMemory()
        {
            for (var round = 0; round < 3; round++)
            {
                try
                {
                    return Fill();
                }
                catch (OutOfMemoryException)
                {
                    s_sum++;
                }
            }

            var after = new byte[500_000];
            if (!Kernel.Check(s_sum == 3 && after[499_999] == 0, "exceptions: no room after running out of memory"))
                return 1;
            Debug.Print("exceptions: running out of memory was caught three times");
            return 0;
        }
    }
}
