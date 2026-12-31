using DotKernel.Core.Sched;
using DotOS.Tests.Host.Infrastructure;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>
/// The whole scheduling policy on a model of 4 and 8 CPUs (two SMT threads per core), the host-side half of
/// M5's exit (plan §6, M5): CPU-bound threads keep every CPU busy; two groups of equal weight get equal CPU
/// whatever their thread counts; no runnable thread starves; a periodic sleeper with a short slice wakes on
/// time under full load; a real-time thread keeps to its budget; affinity holds. Tolerances are far tighter
/// than the kernel's (5 percentage points, 5 ms), since the model has no switch cost or emulator noise.
/// </summary>
public sealed class SchedModelTests
{
    private const long Millisecond = 1_000_000;
    private const long Second = 1000 * Millisecond;

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void CpuBoundThreadsKeepEveryCpuBusy(int cpus)
    {
        var model = new SchedModel(cpus, threadsPerCore: 2);
        var group = new SchedGroup("busy", 1024);
        for (var i = 0; i < 2 * cpus; i++)
            model.Add(group);

        model.Run(2 * Second);

        foreach (var queue in model.Queues)
            Assert.True(queue.IdleTime < Second / 100, $"CPU {queue.Cpu} idle {queue.IdleTime} ns of 2 s");
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void TwoEqualGroupsGetEqualCpuWhateverTheirThreadCounts(int cpus)
    {
        var model = new SchedModel(cpus, threadsPerCore: 2);
        var a = new SchedGroup("a", 1024);
        var b = new SchedGroup("b", 1024);
        for (var i = 0; i < cpus; i++)
            model.Add(a);
        for (var i = 0; i < 4 * cpus; i++)
            model.Add(b);

        model.Run(4 * Second);

        var share = (double)a.RunTime / (a.RunTime + b.RunTime);
        Assert.InRange(share, 0.49, 0.51);
    }

    [Fact]
    public void OnTwoNodesThreadsStayAtHomeWhileThereIsRoom()
    {
        var model = new SchedModel(8, threadsPerCore: 1, cpusPerNode: 4);
        var threads = new List<ModelThread>[] { [], [] };
        for (var i = 0; i < 6; i++)
        {
            var node = i % 2;
            threads[node].Add(model.Add(new SchedGroup("home", 1024) { HomeNode = node }, burst: 2 * Millisecond, period: 5 * Millisecond));
        }

        model.Run(2 * Second);

        Assert.All(threads[0], thread => Assert.All(thread.RanOn, cpu => Assert.InRange(cpu, 0, 3)));
        Assert.All(threads[1], thread => Assert.All(thread.RanOn, cpu => Assert.InRange(cpu, 4, 7)));
    }

    [Fact]
    public void OnTwoNodesEveryCpuIsUsedAndGroupsGetTheirShares()
    {
        var model = new SchedModel(8, threadsPerCore: 1, cpusPerNode: 4);
        var a = new SchedGroup("a", 1024) { HomeNode = 0 };
        var b = new SchedGroup("b", 1024) { HomeNode = 0 };
        for (var i = 0; i < 8; i++)
            model.Add(a);
        for (var i = 0; i < 32; i++)
            model.Add(b);

        model.Run(4 * Second);

        foreach (var queue in model.Queues)
            Assert.True(queue.IdleTime < Second / 100, $"CPU {queue.Cpu} idle {queue.IdleTime} ns of 4 s");
        Assert.InRange((double)a.RunTime / (a.RunTime + b.RunTime), 0.45, 0.55);
    }

    [Fact]
    public void NoRunnableThreadWaitsLongerThanItsWeightAllows()
    {
        var model = new SchedModel(4, threadsPerCore: 2);
        var heavy = new SchedGroup("heavy", 1024);
        var threads = new List<ModelThread>();
        for (var i = 0; i < 12; i++)
            threads.Add(model.Add(heavy, configure: e => e.Weight = Weights.ForNice(i % 2 == 0 ? -10 : 10)));

        model.Run(10 * Second);

        foreach (var t in threads)
        {
            Assert.True(t.Entity.RunTime > 0, "a thread never ran");
            Assert.True(t.MaxWait < 2 * Second, $"a nice {(t.Entity.Weight > 1024 ? -10 : 10)} thread waited {t.MaxWait} ns");
        }
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void AShortSliceSleeperWakesOnTimeUnderFullLoad(int cpus)
    {
        var model = new SchedModel(cpus, threadsPerCore: 2);
        var load = new SchedGroup("load", 1024);
        for (var i = 0; i < 2 * cpus; i++)
            model.Add(load);
        var latency = new SchedGroup("latency", 1024);
        var sleeper = model.Add(latency, burst: 50_000, period: 2 * Millisecond, configure: e => e.SliceNanoseconds = Millisecond / 2);

        model.Run(2 * Second);

        var sorted = sleeper.Latencies.Order().ToList();
        Assert.True(sorted.Count > 900, $"only {sorted.Count} wake-ups");
        var p99 = sorted[(int)(sorted.Count * 0.99)];
        Assert.True(p99 <= Millisecond, $"99th-percentile lateness {p99} ns");
    }

    [Fact]
    public void ARealTimeThreadKeepsToItsBudgetAndFairThreadsStillRun()
    {
        var model = new SchedModel(1, threadsPerCore: 1);
        var group = new SchedGroup("g", 1024);
        var fair = model.Add(group);
        var realTime = model.Add(group, configure: e =>
        {
            e.Class = SchedClass.RealTime;
            e.Priority = 50;
            e.Budget.Configure(2 * Millisecond, 10 * Millisecond, 0);
        });

        model.Run(2 * Second);

        Assert.InRange(realTime.Entity.RunTime, (long)(0.19 * 2 * Second), (long)(0.201 * 2 * Second));
        Assert.True(fair.Entity.RunTime > (long)(0.79 * 2 * Second), $"fair ran {fair.Entity.RunTime} ns");
    }

    [Fact]
    public void APinnedThreadRunsOnlyWhereItIsAllowed()
    {
        var model = new SchedModel(4, threadsPerCore: 2);
        var group = new SchedGroup("g", 1024);
        for (var i = 0; i < 12; i++)
            model.Add(group);
        var pinned = model.Add(group, configure: e => e.Affinity = 1UL << 3);

        model.Run(Second);

        Assert.Equal([3], pinned.RanOn);
        Assert.True(pinned.Entity.RunTime > 0);
    }
}
