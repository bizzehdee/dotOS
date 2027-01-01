using DotKernel.Core.Debug;
using DotKernel.Core.Sched;
using DotKernel.Core.Smp;
using DotKernel.Core.Threading;
using DotKernel.Core.Time;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Boot
{
    // The fair scheduler at work (#26), M5's exit with -smp 4 and -smp 8,sockets=1,cores=4,threads=2.
    // sched-busy: two CPU-bound threads per CPU for 2 s: every CPU idle under 5 % of the time.
    // sched-groups: groups of equal weight, A with one thread per CPU and B with four, for 4 s: their CPU time
    //   within 5 percentage points.
    // sched-latency: all CPUs loaded as in sched-busy; one thread with a 0.5 ms slice sleeps to a 2 ms cadence
    //   500 times: the 99th percentile of its lateness at most 5 ms.
    // sched-rt: on one CPU a real-time thread with 2 ms per 10 ms and a fair thread, both spinning, for 2 s: the
    //   real-time thread uses at most its 20 % (plus a point), and the fair thread most of the rest.
    // sched-affinity: a thread pinned to the last CPU among spinners runs nowhere else.
    // sched-tickless: with nothing to run, the other CPUs take no timer interrupt in 1 s.
    // sched-turns: one CPU-bound thread more than CPUs, each a group of its own, for 5 s: none gets less than 85 % of what
    //   another gets (#232). Without turns two share a CPU for ever.
    // sched-sleepers: on each CPU, a thread that runs 0.5 ms and sleeps 0.1 ms, and a spinner, in two equal groups, for 3 s:
    //   the sleepers get at least 40 % (#232). If each wake waited for the end of a slice, they would get 16 %.
    // Every scenario stops its threads, joins them and ends the boot itself.
    internal static unsafe class SchedScenarios
    {
        private const long Millisecond = 1_000_000;
        private const int LatencySamples = 500;
        private const long LatencyPeriod = 2 * Millisecond;
        private const long LatencySlice = Millisecond / 2;
        private const long LatencyLimit = 5 * Millisecond;
        private const long SleeperBurst = Millisecond / 2;
        private const long SleeperPause = Millisecond / 10;
        private const int MaxThreads = 64;

        private static int s_stop;
        private static long[] s_samples;
        private static KernelThread[] s_threads;
        private static int s_threadCount;

        public static void Busy()
        {
            var cpus = RequireCpus();
            var before = stackalloc long[cpus];
            for (var i = 0; i < 2 * cpus; i++)
                StartSpinner(null);
            Scheduler.Sleep(100 * Millisecond);
            for (var i = 0; i < cpus; i++)
                before[i] = Scheduler.IdleTime(i);
            const long window = 2000 * Millisecond;
            Scheduler.Sleep(window);
            long worst = 0;
            for (var i = 0; i < cpus; i++)
            {
                var idle = Scheduler.IdleTime(i) - before[i];
                if (idle > worst)
                    worst = idle;
            }

            StopAll();
            KernelLog.Write("sched-busy: ");
            KernelLog.WriteDecimal((ulong)cpus);
            KernelLog.Write(" CPUs, 2 threads each, the most idle ");
            WriteTenths(worst * 1000 / window);
            KernelLog.WriteLine("% of 2000 ms");
            Check(worst * 20 < window, "sched-busy: a CPU was idle 5 % of the time or more");
            KernelStop.Succeed();
        }

        public static void Groups()
        {
            var cpus = RequireCpus();
            var a = Scheduler.CreateGroup("a", Weights.NiceZero);
            var b = Scheduler.CreateGroup("b", Weights.NiceZero);
            for (var i = 0; i < cpus; i++)
                StartSpinner(a);
            for (var i = 0; i < 4 * cpus; i++)
                StartSpinner(b);
            Scheduler.Sleep(4000 * Millisecond);
            StopAll();
            var total = a.RunTime + b.RunTime;
            var shareA = a.RunTime * 1000 / total;
            KernelLog.Write("sched-groups: A (");
            KernelLog.WriteDecimal((ulong)cpus);
            KernelLog.Write(" threads) ");
            WriteTenths(shareA);
            KernelLog.Write("%, B (");
            KernelLog.WriteDecimal((ulong)(4 * cpus));
            KernelLog.Write(" threads) ");
            WriteTenths(1000 - shareA);
            KernelLog.WriteLine("% of their CPU time");
            Check(shareA >= 475 && shareA <= 525, "sched-groups: equal groups differ by more than 5 percentage points");
            KernelStop.Succeed();
        }

        [KernelAllocates]
        public static void Latency()
        {
            var cpus = RequireCpus();
            s_samples = new long[LatencySamples];
            for (var i = 0; i < 2 * cpus; i++)
                StartSpinner(null);
            var sleeper = Scheduler.Create("latency", &MeasureLatency, 0, Scheduler.CreateGroup("latency", Weights.NiceZero));
            Scheduler.SetSlice(sleeper, LatencySlice);
            Scheduler.Start(sleeper);
            Scheduler.Join(sleeper);
            StopAll();

            Sort(s_samples);
            var p99 = s_samples[LatencySamples * 99 / 100];
            var worst = s_samples[LatencySamples - 1];

            KernelLog.Write("sched-latency: 500 wake-ups under full load, 99th percentile ");
            WriteMilliseconds(p99);
            KernelLog.Write(", worst ");
            WriteMilliseconds(worst);
            KernelLog.WriteLine();
            Check(p99 <= LatencyLimit, "sched-latency: the 99th percentile is later than 5 ms");
            KernelStop.Succeed();
        }

        public static void RealTime()
        {
            var cpus = RequireCpus();
            var cpu = cpus - 1;
            var fair = StartSpinner(null, 1UL << cpu);
            var realTime = Scheduler.Create("rt", &Spin, 0);
            Scheduler.SetAffinity(realTime, 1UL << cpu);
            Scheduler.SetRealTime(realTime, 50, 2 * Millisecond, 10 * Millisecond);
            Remember(realTime);
            Scheduler.Start(realTime);
            const long window = 2000 * Millisecond;
            Scheduler.Sleep(window);
            var rtTime = realTime.Entity.RunTime;
            var fairTime = fair.Entity.RunTime;
            StopAll();
            KernelLog.Write("sched-rt: real-time thread ");
            WriteTenths(rtTime * 1000 / window);
            KernelLog.Write("% of its CPU with a 20% budget, fair thread ");
            WriteTenths(fairTime * 1000 / window);
            KernelLog.WriteLine("%");
            Check(rtTime * 100 <= window * 21, "sched-rt: the real-time thread used more than its budget");
            Check(fairTime * 100 >= window * 60, "sched-rt: the fair thread was starved");
            KernelStop.Succeed();
        }

        public static void Affinity()
        {
            var cpus = RequireCpus();
            var cpu = cpus - 1;
            for (var i = 0; i < 2 * cpus; i++)
                StartSpinner(null);
            var pinned = StartSpinner(null, 1UL << cpu);
            Scheduler.Sleep(500 * Millisecond);
            var ranOn = pinned.CpusRunOn;
            StopAll();
            KernelLog.Write("sched-affinity: a thread pinned to CPU ");
            KernelLog.WriteDecimal((ulong)cpu);
            KernelLog.Write(" ran on CPUs ");
            KernelLog.WriteHex(ranOn, 1);
            KernelLog.WriteLine();
            Check(ranOn == 1UL << cpu, "sched-affinity: the pinned thread ran on another CPU");
            KernelStop.Succeed();
        }

        public static void Tickless()
        {
            var cpus = RequireCpus();
            Scheduler.Sleep(200 * Millisecond);
            var before = stackalloc long[cpus];
            for (var i = 0; i < cpus; i++)
                before[i] = Scheduler.TimerInterrupts(i);
            Scheduler.Sleep(1000 * Millisecond);
            long others = 0;
            for (var i = 0; i < cpus; i++)
            {
                if (i != Cpus.BootIndex)
                    others += Scheduler.TimerInterrupts(i) - before[i];
            }

            KernelLog.Write("sched-tickless: the other CPUs took ");
            KernelLog.WriteDecimal((ulong)others);
            KernelLog.WriteLine(" timer interrupts in 1000 ms with nothing to run");
            Check(others == 0, "sched-tickless: an idle CPU took timer interrupts");
            KernelStop.Succeed();
        }

        [KernelAllocates]
        public static void Turns()
        {
            var cpus = RequireCpus();
            var groups = new SchedGroup[cpus + 1];
            for (var i = 0; i <= cpus; i++)
                StartSpinner(groups[i] = Scheduler.CreateGroup("turn", Weights.NiceZero));
            Scheduler.Sleep(5000 * Millisecond);
            StopAll();
            var least = long.MaxValue;
            long most = 0;
            for (var i = 0; i <= cpus; i++)
            {
                var time = groups[i].RunTime;
                least = time < least ? time : least;
                most = time > most ? time : most;
            }

            KernelLog.Write("sched-turns: of ");
            KernelLog.WriteDecimal((ulong)(cpus + 1));
            KernelLog.Write(" threads the last got ");
            WriteTenths(least * 1000 / most);
            KernelLog.WriteLine("% of what the first got");
            Check(least * 100 >= most * 85, "sched-turns: a thread kept a CPU to itself while others shared one");
            KernelStop.Succeed();
        }

        [KernelAllocates]
        public static void Sleepers()
        {
            var cpus = RequireCpus();
            var sleepers = Scheduler.CreateGroup("sleepers", Weights.NiceZero);
            var spinners = Scheduler.CreateGroup("spinners", Weights.NiceZero);
            for (var i = 0; i < cpus; i++)
            {
                StartSpinner(spinners, 1UL << i);
                var sleeper = Scheduler.Create("sleeper", &RunAndSleep, 0, sleepers);
                Scheduler.SetAffinity(sleeper, 1UL << i);
                Remember(sleeper);
                Scheduler.Start(sleeper);
            }

            Scheduler.Sleep(3000 * Millisecond);
            StopAll();
            var share = sleepers.RunTime * 1000 / (sleepers.RunTime + spinners.RunTime);
            KernelLog.Write("sched-sleepers: threads that sleep often got ");
            WriteTenths(share);
            KernelLog.WriteLine("% of their and the others' CPU time");
            Check(share >= 400 && share <= 600, "sched-sleepers: a group gains or loses by how often it sleeps");
            KernelStop.Succeed();
        }

        private static void RunAndSleep(nint unused)
        {
            while (HalCpu.LoadAcquire(ref s_stop) == 0)
            {
                var since = (long)Clock.Nanoseconds;
                while ((long)Clock.Nanoseconds - since < SleeperBurst)
                {
                }

                Scheduler.Sleep(SleeperPause);
            }
        }

        private static int RequireCpus()
        {
            if (Cpus.OnlineCount < 2)
                KernelStop.Fail("sched: these scenarios need several CPUs");
            HalCpu.EnableInterrupts();
            return Cpus.Count;
        }

        [KernelAllocates]
        private static KernelThread StartSpinner(SchedGroup group, ulong affinity = SchedEntity.AllCpus)
        {
            var thread = Scheduler.Create("spin", &Spin, 0, group);
            Scheduler.SetAffinity(thread, affinity);
            Remember(thread);
            Scheduler.Start(thread);
            return thread;
        }

        [KernelAllocates]
        private static void Remember(KernelThread thread)
        {
            s_threads ??= new KernelThread[MaxThreads];
            if (s_threadCount == MaxThreads)
                KernelStop.Fail("sched: too many threads");
            s_threads[s_threadCount++] = thread;
        }

        private static void StopAll()
        {
            System.Threading.Volatile.Write(ref s_stop, 1);
            for (var i = 0; i < s_threadCount; i++)
                Scheduler.Join(s_threads[i]);
            s_threadCount = 0;
        }

        // CPU-bound until told to stop; the acquire load keeps the flag from being read once and kept.
        private static void Spin(nint unused)
        {
            ulong work = 0;
            while (HalCpu.LoadAcquire(ref s_stop) == 0)
                work++;
        }

        private static void MeasureLatency(nint unused)
        {
            var due = (long)Clock.Nanoseconds + LatencyPeriod;
            for (var i = 0; i < LatencySamples; i++)
            {
                Scheduler.SleepUntil(due);
                var late = (long)Clock.Nanoseconds - due;
                s_samples[i] = late < 0 ? 0 : late;
                due += LatencyPeriod;
                var now = (long)Clock.Nanoseconds;
                if (due <= now)
                    due = now + LatencyPeriod;
            }
        }

        private static void Sort(long[] values)
        {
            for (var i = 1; i < values.Length; i++)
            {
                var value = values[i];
                var j = i - 1;
                while (j >= 0 && values[j] > value)
                {
                    values[j + 1] = values[j];
                    j--;
                }

                values[j + 1] = value;
            }
        }

        private static void Check(bool condition, string failure)
        {
            if (!condition)
                KernelStop.Fail(failure);
        }

        // "12.3" from 123 tenths.
        private static void WriteTenths(long tenths)
        {
            if (tenths < 0)
                tenths = 0;
            KernelLog.WriteDecimal((ulong)(tenths / 10));
            KernelLog.Write(".");
            KernelLog.WriteDecimal((ulong)(tenths % 10));
        }

        // "1.234 ms".
        private static void WriteMilliseconds(long nanoseconds)
        {
            KernelLog.WriteDecimal((ulong)(nanoseconds / Millisecond));
            KernelLog.Write(".");
            var micros = nanoseconds % Millisecond / 1000;
            if (micros < 100)
                KernelLog.Write("0");
            if (micros < 10)
                KernelLog.Write("0");
            KernelLog.WriteDecimal((ulong)micros);
            KernelLog.Write(" ms");
        }
    }
}
