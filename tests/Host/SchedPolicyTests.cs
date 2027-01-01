using DotKernel.Core.Sched;
using DotKernel.Hal.Contracts;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>
/// The scheduling policy's pieces (src/Kernel/Core/Sched, #26): EEVDF on one CPU, group shares, the
/// real-time budget's refills, and placement. The whole policy on several CPUs is in SchedModelTests.
/// </summary>
public sealed class SchedPolicyTests
{
    private const long Millisecond = 1_000_000;

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 5)]
    [InlineData(-5, 5)]
    public void TwoThreadsOnOneCpuGetTimeInProportionToTheirWeights(int niceA, int niceB)
    {
        var group = new SchedGroup("g", 1024);
        var a = new SchedEntity("a", group) { Weight = Weights.ForNice(niceA) };
        var b = new SchedEntity("b", group) { Weight = Weights.ForNice(niceB) };
        var queue = new RunQueue(0);
        queue.Enqueue(a, 0);
        queue.Enqueue(b, 0);

        RunAlone(queue, 0, 3000 * Millisecond);

        var expected = (double)a.Weight / b.Weight;
        Assert.InRange((double)a.RunTime / b.RunTime, expected * 0.97, expected * 1.03);
    }

    // Scheduling-context lending (#39) swaps a running thread's entity for a borrowed one in place: the time before the
    // swap is the first entity's and its group's, and the time after it the second's.
    [Fact]
    public void SwappingTheRunningEntityChargesEachItsOwnTime()
    {
        var serverGroup = new SchedGroup("server", 1024);
        var clientGroup = new SchedGroup("client", 1024);
        var own = new SchedEntity("server", serverGroup);
        var lent = new SchedEntity("client", clientGroup) { Runner = "server" };
        var queue = new RunQueue(0);
        queue.Enqueue(own, 0);
        queue.SetCurrent(own, 0);

        queue.Account(2 * Millisecond);
        queue.Dequeue(own);
        queue.Enqueue(lent, 2 * Millisecond);
        queue.SetCurrent(lent, 2 * Millisecond);
        queue.Account(7 * Millisecond);

        Assert.Equal(2 * Millisecond, own.RunTime);
        Assert.Equal(2 * Millisecond, serverGroup.RunTime);
        Assert.Equal(5 * Millisecond, lent.RunTime);
        Assert.Equal(5 * Millisecond, clientGroup.RunTime);
        Assert.Same(lent, queue.Current);
        Assert.False(own.IsQueued);
        Assert.Equal(0, lent.Cpu);
    }

    [Fact]
    public void AThreadThatHadACpuToItselfPaysNothingToTheOneThatMovesThere()
    {
        // #232: that CPU made no decision meanwhile, so the time was not charged yet.
        var (alone, running, moved) = (new SchedEntity("alone", new SchedGroup("a", 1024)), new SchedEntity("running", new SchedGroup("b", 1024)), new SchedEntity("moved", new SchedGroup("c", 1024)));
        var (from, to) = (new RunQueue(0), new RunQueue(1));
        to.Enqueue(alone, 0);
        to.SetCurrent(alone, 0);
        from.Enqueue(running, 0);
        from.SetCurrent(running, 0);
        from.Enqueue(moved, 0);

        from.MoveTo(to, moved, 100 * Millisecond);
        RunAlone(to, 100 * Millisecond, 160 * Millisecond);

        Assert.Equal(100 * Millisecond, running.RunTime);
        Assert.InRange(alone.RunTime, 120 * Millisecond, 135 * Millisecond);
        Assert.InRange(moved.RunTime, 25 * Millisecond, 40 * Millisecond);
    }

    [Fact]
    public void TheCpuWhoseTurnIsTheLongestAgoIsNext()
    {
        // #232. Two threads on CPUs 0 and 1, one on each of the others, of which the last two are another node.
        var now = 1000 * Millisecond;
        var cpus = Cpus(6, threadsPerCore: 1, cpusPerNode: 4);
        long[] turns = [700, 800, 850, 600, 0, 0];
        for (var i = 0; i < cpus.Length; i++)
            (cpus[i].Count, cpus[i].Load, cpus[i].TurnAt) = (i < 2 ? 2 : 1, i < 2 ? 2048 : 1024, turns[i] * Millisecond);

        Assert.Equal(3, Placement.FindTurn(0, now, cpus));
        // CPU 0 waits for longer: it goes first, unless it does not take the chance.
        cpus[1].TurnAt = 850 * Millisecond;
        Assert.Equal(-1, Placement.FindTurn(1, now, cpus));
        Assert.Equal(3, Placement.FindTurn(1, now + 100 * Millisecond, cpus));
        // Nobody has two turns within 100 ms.
        cpus[3].TurnAt = 950 * Millisecond;
        Assert.Equal(2, Placement.FindTurn(0, now, cpus));
        cpus[2].TurnAt = 950 * Millisecond;
        Assert.Equal(-1, Placement.FindTurn(0, now, cpus));
        // One thread alone stays where it is.
        Assert.Equal(-1, Placement.FindTurn(4, now, cpus));
    }

    [Fact]
    public void AnEligibleThreadWithTheEarliestDeadlineRunsNext()
    {
        var group = new SchedGroup("g", 1024);
        var queue = new FairQueue();
        var a = Entity(group, slice: 3 * Millisecond);
        var b = Entity(group, slice: 1 * Millisecond);
        queue.Enqueue(a);
        queue.Enqueue(b);

        Assert.True(queue.Eligible(a) && queue.Eligible(b));
        Assert.Same(b, queue.Pick(null));
        queue.Charge(b, 2 * Millisecond);
        Assert.False(queue.Eligible(b));
        Assert.Same(a, queue.Pick(b));
    }

    [Fact]
    public void LagIsKeptAcrossASleepAndClamped()
    {
        var group = new SchedGroup("g", 1024);
        var queue = new FairQueue();
        var busy = Entity(group);
        var sleeper = Entity(group);
        queue.Enqueue(busy);
        queue.Enqueue(sleeper);
        queue.Charge(sleeper, 4 * Millisecond);
        queue.Dequeue(sleeper);
        Assert.True(sleeper.VLag < 0, "a thread that ran ahead leaves with negative lag");

        queue.Charge(busy, 50 * Millisecond);
        queue.Enqueue(sleeper);
        Assert.False(queue.Eligible(sleeper), "it comes back still owing the time it ran ahead");

        var limit = FairQueue.Virtual(2 * FairQueue.BaseSliceNanoseconds, sleeper);
        queue.Dequeue(sleeper);
        Assert.InRange(sleeper.VLag, -limit, limit);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(32)]
    public void AGroupsThreadsTogetherCarryTheGroupsWeight(int threads)
    {
        long total = 0;
        for (var i = 0; i < threads; i++)
            total += Weights.Effective(1024, 1024, threads * 1024L);
        Assert.InRange(total, Weights.NiceZeroLoad - threads, Weights.NiceZeroLoad);
    }

    [Fact]
    public void ABudgetNeverAllowsMoreThanItsBudgetInAnyPeriodLongWindow()
    {
        var budget = new RtBudget();
        const long period = 10 * Millisecond, allowed = 2 * Millisecond;
        budget.Configure(allowed, period, 0);
        var random = new Random(26);
        var runs = new List<(long Start, long Length)>();
        long now = 0;
        for (var step = 0; step < 2000; step++)
        {
            var available = budget.Available(now);
            if (available == 0)
            {
                now = Math.Max(now, budget.NextRefill);
                continue;
            }

            var length = Math.Min(available, (long)random.Next(1, 3_000_000));
            runs.Add((now, length));
            budget.Charge(length, now);
            Assert.Equal(allowed, budget.Total);
            now += length + random.Next(0, 4_000_000);
            if (random.Next(4) == 0)
                budget.Unblock(now);
        }

        foreach (var (start, _) in runs)
        {
            var used = runs.Where(r => r.Start >= start && r.Start < start + period)
                .Sum(r => Math.Min(r.Length, start + period - r.Start));
            Assert.True(used <= allowed, $"{used} ns used in the period from {start}");
        }
    }

    [Fact]
    public void ABudgetEqualToItsPeriodDoesNotLimit()
    {
        var budget = new RtBudget();
        budget.Configure(5 * Millisecond, 5 * Millisecond, 0);
        budget.Charge(50 * Millisecond, 0);
        Assert.False(budget.IsLimited);
        Assert.Equal(5 * Millisecond, budget.Available(1));
    }

    [Fact]
    public void PlacementPrefersTheLastCpuWhenIdleThenAnIdleCoreThenAnIdleSibling()
    {
        // 4 cores × 2 threads; CPU 0 busy, so core 0's sibling (CPU 1) is idle but not a whole core.
        var cpus = Cpus(8, threadsPerCore: 2);
        cpus[0].Idle = false;
        cpus[0].Count = 1;
        var entity = new SchedEntity("t", new SchedGroup("g", 1024));

        Assert.Equal(3, Placement.Choose(entity, 3, cpus));
        Assert.Equal(2, Placement.Choose(entity, 0, cpus));
        for (var i = 2; i < 8; i++)
        {
            cpus[i].Idle = false;
            cpus[i].Count = 1;
        }

        Assert.Equal(1, Placement.Choose(entity, 0, cpus));
    }

    [Fact]
    public void PlacementHonoursAffinityAndPrefersTheSameNode()
    {
        var cpus = Cpus(8, threadsPerCore: 1, cpusPerNode: 4);
        for (var i = 0; i < 8; i++)
        {
            cpus[i].Idle = false;
            cpus[i].Count = 2;
            cpus[i].Load = Weights.NiceZeroLoad * 2;
        }

        cpus[2].Load = Weights.NiceZeroLoad;
        cpus[6].Load = Weights.NiceZeroLoad / 2;
        var entity = new SchedEntity("t", new SchedGroup("g", 1024));

        Assert.Equal(2, Placement.Choose(entity, 1, cpus));
        entity.Affinity = 1UL << 5;
        Assert.Equal(5, Placement.Choose(entity, 1, cpus));
    }

    [Fact]
    public void AThreadWhoseCpusAreOffRunsOnAnyOther()
    {
        var cpus = Cpus(4, threadsPerCore: 1);
        var entity = new SchedEntity("t", new SchedGroup("g", 1024)) { Affinity = 1UL << 2 };
        cpus[2].Online = false;
        Assert.NotEqual(2, Placement.Choose(entity, 2, cpus));
        cpus[2].Online = true;
        Assert.Equal(2, Placement.Choose(entity, 0, cpus));
        // One of its two is enough to keep it there.
        entity.Affinity |= 1UL << 3;
        cpus[2].Online = false;
        Assert.Equal(3, Placement.Choose(entity, 0, cpus));
    }

    [Fact]
    public void OnHybridMachinesFairThreadsPreferPerformanceAndIdleClassEfficiencyCores()
    {
        var cpus = Cpus(4, threadsPerCore: 1);
        cpus[0].Class = cpus[1].Class = CoreClass.Efficiency;
        cpus[2].Class = cpus[3].Class = CoreClass.Performance;
        var fair = new SchedEntity("f", new SchedGroup("g", 1024));
        var background = new SchedEntity("b", new SchedGroup("g", 1024)) { Class = SchedClass.Idle };

        Assert.Equal(2, Placement.Choose(fair, -1, cpus));
        Assert.Equal(0, Placement.Choose(background, -1, cpus));
    }

    [Fact]
    public void AnIdleCpuStealsFromTheNearestBusyCpu()
    {
        var cpus = Cpus(8, threadsPerCore: 2, cpusPerNode: 4);
        cpus[1].Count = 3;
        cpus[1].Load = 3 * Weights.NiceZeroLoad;
        cpus[6].Count = 5;
        cpus[6].Load = 5 * Weights.NiceZeroLoad;

        Assert.Equal(1, Placement.FindBusiest(0, cpus));
        Assert.Equal(6, Placement.FindBusiest(7, cpus));
    }

    [Fact]
    public void AThreadGoesHomeWhenThatHasAnIdleCpuAndElsewhereWhenNot()
    {
        var cpus = Cpus(8, threadsPerCore: 1, cpusPerNode: 4);
        var entity = new SchedEntity("t", new SchedGroup("g", 1024) { HomeNode = 1 });

        Assert.Equal(4, Placement.Choose(entity, 0, cpus));         // home, although its last CPU is idle
        Assert.Equal(6, Placement.Choose(entity, 6, cpus));
        for (var i = 4; i < 8; i++)
        {
            cpus[i].Idle = false;
            cpus[i].Count = 1;
            cpus[i].Load = Weights.NiceZeroLoad;
        }

        Assert.Equal(2, Placement.Choose(entity, 2, cpus));         // no CPU stays idle for it
        Assert.Equal(0, Placement.Choose(entity, 5, cpus));
        for (var i = 0; i < 4; i++)
        {
            cpus[i].Idle = false;
            cpus[i].Count = 1;
            cpus[i].Load = Weights.NiceZeroLoad;
        }

        Assert.InRange(Placement.Choose(entity, 2, cpus), 4, 7);    // all busy: home
    }

    [Fact]
    public void LoadsOnTwoNodesMayDifferByAQuarter()
    {
        var cpus = Cpus(4, threadsPerCore: 1, cpusPerNode: 2);
        for (var i = 0; i < 4; i++)
        {
            cpus[i].Idle = false;
            cpus[i].Count = 8;
            cpus[i].Load = 8 * Weights.NiceZeroLoad;
        }

        cpus[0].Load = 6 * Weights.NiceZeroLoad;
        cpus[1].Load = 6 * Weights.NiceZeroLoad;
        Assert.Equal(-1, Placement.FindImbalance(0, cpus));
        cpus[3].Load = 9 * Weights.NiceZeroLoad;
        Assert.Equal(3, Placement.FindImbalance(0, cpus));
        cpus[1].Load = 7 * Weights.NiceZeroLoad;
        cpus[3].Load = 8 * Weights.NiceZeroLoad;
        Assert.Equal(1, Placement.FindImbalance(0, cpus));          // within a node any difference counts
    }

    [Fact]
    public void WhatIsTakenToAnotherNodeIsFirstWhatIsAtHomeThere()
    {
        var queue = new RunQueue(0);
        var entities = new[] { 0, -1, 1, 0 }.Select(home => new SchedEntity("t" + home, new SchedGroup("g", 1024) { HomeNode = home })).ToArray();
        foreach (var entity in entities)
            queue.Enqueue(entity, 0);
        queue.RefreshWeights();

        Assert.Same(entities[2], queue.FindStealable(~0UL, 0, from: 0, to: 1));
        Assert.Same(entities[2], queue.FindStealable(~0UL, 1L << 40, from: 0, to: 1));
        queue.Dequeue(entities[2]);
        Assert.Same(entities[1], queue.FindStealable(~0UL, 0, from: 0, to: 1));
        queue.Dequeue(entities[1]);
        Assert.NotNull(queue.FindStealable(~0UL, 0, from: 0, to: 1));       // rather than an idle CPU
    }

    internal static void RunAlone(RunQueue queue, long from, long to)
    {
        var now = from;
        queue.SetCurrent(queue.PickNext(now), now);
        while (now < to)
        {
            var next = queue.NextEvent(now);
            now = next == 0 || next > to ? to : next;
            queue.Account(now);
            queue.RefreshWeights();
            queue.SetCurrent(queue.PickNext(now), now);
        }
    }

    internal static CpuView[] Cpus(int count, int threadsPerCore, int cpusPerNode = 64)
    {
        var cpus = new CpuView[count];
        for (var i = 0; i < count; i++)
        {
            cpus[i] = new CpuView
            {
                Online = true,
                Idle = true,
                Load = 0,
                Count = 0,
                Core = i / threadsPerCore,
                LastLevelCache = i / cpusPerNode,
                Node = i / cpusPerNode,
                Class = CoreClass.Unknown,
            };
        }

        return cpus;
    }

    private static SchedEntity Entity(SchedGroup group, long slice = FairQueue.BaseSliceNanoseconds)
    {
        var entity = new SchedEntity("e", group) { SliceNanoseconds = slice };
        entity.EffectiveWeight = Weights.NiceZeroLoad;
        return entity;
    }
}
