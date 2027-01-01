using DotKernel.Core.Sched;

namespace DotOS.Tests.Host.Infrastructure;

/// <summary>
/// A discrete-event model of several CPUs driving the kernel's scheduling policy (src/Kernel/Core/Sched)
/// as the kernel does: each CPU decides at its queue's next event, wakes go through placement and may preempt,
/// an idle CPU steals from the busiest, and a busy CPU balances every 20 ms and lets threads take turns. No locks and no switch cost.
/// </summary>
internal sealed class SchedModel
{
    private const long BalancePeriod = 20_000_000;

    private readonly RunQueue[] _queues;
    private readonly CpuView[] _views;
    private readonly long[] _nextBalance;
    private readonly long[] _due;
    private readonly List<ModelThread> _threads = [];

    public SchedModel(int cpus, int threadsPerCore, int cpusPerNode = 64)
    {
        _queues = Enumerable.Range(0, cpus).Select(i => new RunQueue(i)).ToArray();
        _views = SchedPolicyTestsAccess.Cpus(cpus, threadsPerCore, cpusPerNode);
        _nextBalance = new long[cpus];
        _due = new long[cpus];
    }

    public long Now { get; private set; }

    public IReadOnlyList<RunQueue> Queues => _queues;

    /// <summary>Adds a thread that runs <paramref name="burst"/> ns, sleeps until <paramref name="period"/> after it woke, and repeats; 0 burst means it never sleeps.</summary>
    public ModelThread Add(SchedGroup group, long burst = 0, long period = 0, Action<SchedEntity>? configure = null)
    {
        var thread = new ModelThread(new SchedEntity(null!, group), burst, period);
        configure?.Invoke(thread.Entity);
        _threads.Add(thread);
        thread.Due = Now;
        Wake(thread);
        return thread;
    }

    public void Run(long duration)
    {
        var end = Now + duration;
        while (Now < end)
        {
            var next = end;
            for (var c = 0; c < _queues.Length; c++)
                next = Math.Min(next, _due[c]);
            foreach (var t in _threads)
            {
                if (t.Sleeping)
                    next = Math.Min(next, t.WakeAt);
            }

            Now = Math.Max(Now, next);
            foreach (var t in _threads.Where(t => t.Sleeping && t.WakeAt <= Now).ToList())
                Wake(t);
            for (var c = 0; c < _queues.Length; c++)
            {
                if (_due[c] <= Now)
                    Decide(c);
            }
        }

        for (var c = 0; c < _queues.Length; c++)
            _queues[c].Account(Now);
    }

    // As the kernel arms its timer: once per decision, from the state at that decision.
    private long NextDecision(int cpu)
    {
        var queue = _queues[cpu];
        var next = queue.NextEvent(Now);
        if (next == 0)
            next = long.MaxValue;
        if (queue.Current?.Owner is ModelThread { Burst: > 0 } t)
            next = Math.Min(next, t.RunSince + t.BurstLeft);
        if (queue.Count > 1)
            next = Math.Min(next, _nextBalance[cpu]);
        if (queue.Current == null && queue.Count > 0)
            next = Now;
        return next;
    }

    // What is left of a burst, before the queue is charged.
    private void Settle(int cpu)
    {
        if (_queues[cpu].Current?.Owner is ModelThread { Burst: > 0 } running)
        {
            running.BurstLeft -= Now - running.RunSince;
            running.RunSince = Now;
        }
    }

    private void Decide(int cpu)
    {
        var queue = _queues[cpu];
        queue.Account(Now);
        if (queue.Current?.Owner is ModelThread current)
        {
            if (current.Burst > 0)
            {
                current.BurstLeft -= Now - current.RunSince;
                current.RunSince = Now;
                if (current.BurstLeft <= 0)
                {
                    queue.Dequeue(current.Entity);
                    current.Sleeping = true;
                    current.WakeAt = current.Due + current.Period;
                    current.Due = current.WakeAt;
                }
            }
        }

        if (queue.Count > 1 && Now >= _nextBalance[cpu])
        {
            _nextBalance[cpu] = Now + BalancePeriod;
            Balance(cpu);
        }

        queue.RefreshWeights();
        var pick = queue.PickNext(Now);
        if (pick == null)
        {
            Refresh();
            var victim = Placement.FindBusiest(cpu, _views);
            var stolen = victim >= 0 ? _queues[victim].FindStealable(1UL << cpu, 0, _views[victim].Node, _views[cpu].Node) : null;
            if (stolen != null)
            {
                _queues[victim].Dequeue(stolen);
                queue.Enqueue(stolen, Now);
                pick = queue.PickNext(Now);
            }
        }

        Switch(cpu, pick);
    }

    private void Balance(int cpu)
    {
        Refresh();
        if (Narrow(cpu))
            return;
        var lighter = Placement.FindTurn(cpu, Now, _views);
        if (lighter < 0)
            return;
        var moved = _queues[cpu].FindForTurn(1UL << lighter, _views[cpu].Load - _views[lighter].Load);
        if (moved == null)
            return;
        moved.TurnAt = _queues[cpu].TurnAt = _queues[lighter].TurnAt = Now;
        Move(moved, cpu, lighter);
    }

    private bool Narrow(int cpu)
    {
        var other = Placement.FindImbalance(cpu, _views);
        if (other < 0)
            return false;
        var gap = _views[other].Load - _views[cpu].Load;
        var (from, to) = gap > 0 ? (other, cpu) : (cpu, other);
        var moved = _queues[from].FindStealable(1UL << to, gap > 0 ? gap : -gap, _views[from].Node, _views[to].Node);
        if (moved == null)
            return false;
        Move(moved, from, to);
        return true;
    }

    private void Move(SchedEntity moved, int from, int to)
    {
        Settle(from);
        Settle(to);
        _queues[from].MoveTo(_queues[to], moved, Now);
        if (_queues[to].Current == null)
            Decide(to);
        else
            _due[to] = Math.Min(_due[to], NextDecision(to));
    }

    private void Switch(int cpu, SchedEntity? pick)
    {
        var queue = _queues[cpu];
        var previous = queue.Current;
        if (previous?.Owner is ModelThread before && previous != pick)
            before.RunnableSince = Now;
        queue.SetCurrent(pick, Now);
        if (pick?.Owner is ModelThread after)
        {
            after.RanOn.Add(cpu);
            if (previous != pick)
            {
                after.MaxWait = Math.Max(after.MaxWait, Now - after.RunnableSince);
                after.RunSince = Now;
                if (after.LatencyPending)
                {
                    after.Latencies.Add(Now - after.Due);
                    after.LatencyPending = false;
                }
            }
        }

        _due[cpu] = NextDecision(cpu);
        Refresh();
    }

    private void Wake(ModelThread thread)
    {
        thread.Sleeping = false;
        thread.BurstLeft = thread.Burst;
        thread.LatencyPending = thread.Burst > 0;
        thread.RunnableSince = Now;
        Refresh();
        var cpu = Placement.Choose(thread.Entity, thread.Entity.Cpu, _views);
        var queue = _queues[cpu];
        queue.Account(Now);
        if (queue.Current?.Owner is ModelThread running && running.Burst > 0)
        {
            running.BurstLeft -= Now - running.RunSince;
            running.RunSince = Now;
        }

        queue.Enqueue(thread.Entity, Now);
        queue.ShouldPreempt(thread.Entity);
        // The kernel decides after every wake: a running thread that is ahead of its share goes then.
        Decide(cpu);
        Refresh();
    }

    // As the kernel's balancer does under each CPU's lock: a CPU that runs one thread makes no decisions, so
    // its weights are refreshed when its load is read.
    private void Refresh()
    {
        for (var c = 0; c < _queues.Length; c++)
        {
            _queues[c].RefreshWeights();
            _views[c].Idle = _queues[c].Current == null && _queues[c].Count == 0;
            _views[c].Count = _queues[c].Count;
            _views[c].Load = _queues[c].Load;
            _views[c].TurnAt = _queues[c].TurnAt;
        }
    }
}

internal sealed class ModelThread
{
    public ModelThread(SchedEntity entity, long burst, long period)
    {
        Entity = new SchedEntity(this, entity.Group);
        Burst = burst;
        Period = period;
    }

    public SchedEntity Entity { get; }

    public long Burst { get; }

    public long Period { get; }

    public long BurstLeft { get; set; }

    public long RunSince { get; set; }

    public long RunnableSince { get; set; }

    public long MaxWait { get; set; }

    public bool Sleeping { get; set; }

    public long WakeAt { get; set; }

    public long Due { get; set; }

    public bool LatencyPending { get; set; }

    public List<long> Latencies { get; } = [];

    public HashSet<int> RanOn { get; } = [];
}

internal static class SchedPolicyTestsAccess
{
    public static CpuView[] Cpus(int count, int threadsPerCore, int cpusPerNode) =>
        DotOS.Tests.Host.SchedPolicyTests.Cpus(count, threadsPerCore, cpusPerNode);
}
