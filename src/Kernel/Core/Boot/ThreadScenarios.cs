using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DotKernel.Core.Debug;
using DotKernel.Core.Interrupts;
using DotKernel.Core.Mm;
using DotKernel.Core.Threading;
using DotKernel.Core.Time;

namespace DotKernel.Core.Boot
{
    // Kernel threads on one CPU (#23).
    // threads: four threads each fill every callee-saved register and the FP rounding control with their
    //   own pattern, yield to the others 200 times, and check them after every yield.
    // preempt: four threads each fill every general and FP/SIMD register, then spin without yielding while
    //   the tick preempts them, at least 3 times each, and check them.
    // Both end with every thread joined and every stack frame given back.
    // stack-overflow: a thread recurses until it overflows its stack, which must panic.
    internal static unsafe class ThreadScenarios
    {
        private const int ThreadCount = 4;
        private const int Yields = 200;
        private const ulong SpinIterations = 2_000_000;
        private const ulong MinimumPreemptions = 3;
        private const int MaximumSpins = 2000;
        private const ulong PatternBase = 0x5A00_0000_0000_0000;
        private const ulong NoPreemptionsSeen = 0xFFFF_FFFF_FFFF_FFFF;

        private static Results s_results;

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_test_callee_saved")]
        private static extern ulong CheckCalleeSaved(ulong pattern);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_test_spin_all")]
        private static extern ulong SpinAll(ulong pattern, ulong iterations);

        public static void Threads()
        {
            RunThreads(&CalleeSavedThread);
            for (var i = 0; i < ThreadCount; i++)
            {
                if (s_results.Mismatches[i] != 0)
                    Fail("threads: thread ", i, " lost a callee-saved register across a switch");
            }

            KernelLog.WriteLine("threads: 4 threads, 200 yields each, every callee-saved register kept");
            KernelStop.Succeed();
        }

        public static void Preempt()
        {
            if (!InterruptStartup.Available)
                KernelStop.Fail("interrupts are not available");

            Tick.Start();
            HalCpu.EnableInterrupts();
            RunThreads(&SpinAllThread);
            HalCpu.DisableInterrupts();
            Tick.Stop();

            var fewest = NoPreemptionsSeen;
            for (var i = 0; i < ThreadCount; i++)
            {
                if (s_results.Mismatches[i] != 0)
                    Fail("preempt: thread ", i, " lost a register across a preemption");
                if (s_results.Preemptions[i] < MinimumPreemptions)
                    Fail("preempt: thread ", i, " was not preempted 3 times");
                if (s_results.Preemptions[i] < fewest)
                    fewest = s_results.Preemptions[i];
            }

            KernelLog.Write("preempt: 4 threads, each preempted at least ");
            KernelLog.WriteDecimal(fewest);
            KernelLog.WriteLine(" times, every register kept");
            KernelStop.Succeed();
        }

        public static void StackOverflow()
        {
            var thread = Scheduler.Create("overflow", &Recurse, 0);
            Scheduler.Start(thread);
            Scheduler.Join(thread);
            KernelStop.Fail("stack-overflow: the thread returned");
        }

        // Creates, starts and joins four threads, then checks every stack frame came back.
        [KernelAllocates]
        private static void RunThreads(delegate*<nint, void> start)
        {
            var framesBefore = PhysicalMemory.FreeFrames;
            var stacksBefore = KernelStacks.InUse;
            var threads = new KernelThread[ThreadCount];
            for (var i = 0; i < ThreadCount; i++)
                threads[i] = Scheduler.Create("test", start, i);
            for (var i = 0; i < ThreadCount; i++)
                Scheduler.Start(threads[i]);
            for (var i = 0; i < ThreadCount; i++)
                Scheduler.Join(threads[i]);
            Kernel.Free(threads);

            if (KernelStacks.InUse != stacksBefore)
                KernelStop.Fail("a joined thread's stack was not freed");
            if (PhysicalMemory.FreeFrames != framesBefore)
                KernelStop.Fail("frames were not all given back after the threads were joined");
        }

        private static void CalleeSavedThread(nint index)
        {
            ulong mismatches = 0;
            for (var i = 0; i < Yields; i++)
                mismatches |= CheckCalleeSaved(Pattern(index, (ulong)i));
            s_results.Mismatches[index] = mismatches;
        }

        private static void SpinAllThread(nint index)
        {
            ulong mismatches = 0;
            var thread = Scheduler.Current;
            for (var i = 0; i < MaximumSpins && thread.Preemptions < MinimumPreemptions; i++)
                mismatches |= SpinAll(Pattern(index, (ulong)i), SpinIterations);
            s_results.Mismatches[index] = mismatches;
            s_results.Preemptions[index] = thread.Preemptions;
        }

        // Distinct per thread (bits 32 and up) and per round; the low two bits pick the rounding mode.
        private static ulong Pattern(nint index, ulong round) =>
            PatternBase | ((ulong)index << 32) | (round << 4) | (((ulong)index + round) & 3);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Recurse(nint depth)
        {
            var buffer = stackalloc byte[256];
            buffer[0] = (byte)depth;
            Recurse(depth + 1);
            KernelLog.WriteHex(buffer[0], 2);
        }

        // The routines' patterns stay in registers across Scheduler.Yield, called from them through here.
        [UnmanagedCallersOnly(EntryPoint = "dk_test_yield")]
        private static void TestYield() => Scheduler.Yield();

        private static void Fail(string before, int index, string after)
        {
            KernelLog.Write(before);
            KernelLog.WriteDecimal((ulong)index);
            KernelLog.WriteLine(after);
            KernelStop.Fail("thread scenario failed");
        }

        private struct Results
        {
            public fixed ulong Mismatches[ThreadCount];
            public fixed ulong Preemptions[ThreadCount];
        }
    }
}
