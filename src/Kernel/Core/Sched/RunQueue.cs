#nullable disable

namespace DotKernel.Core.Sched
{
    /// <summary>
    /// One CPU's runnable entities (#26): real-time (highest priority with budget left, round-robin within a
    /// priority), fair (<see cref="FairQueue"/>) and idle class (first in, first out), the entity running, and
    /// the CPU's accounting. Pure policy: the kernel holds the CPU's lock around every call and does the
    /// switching; the host tests drive it from a model.
    /// </summary>
    internal sealed class RunQueue
    {
        /// <summary>The round-robin slice for a real-time thread whose budget does not limit it.</summary>
        public const long RealTimeSliceNanoseconds = 10_000_000;

        private SchedEntity _realTime;
        private SchedEntity _idleHead;
        private SchedEntity _idleTail;
        private long _currentSince;
        private long _sliceUsed;
        private bool _sliceExpired;
        private long _protectedUntil;

        [KernelAllocates]
        public RunQueue(int cpu)
        {
            Cpu = cpu;
            Fair = new FairQueue();
        }

        public int Cpu { get; }

        public FairQueue Fair { get; }

        /// <summary>The entity on the CPU, or null when the CPU runs its idle thread.</summary>
        public SchedEntity Current { get; private set; }

        public int RealTimeCount { get; private set; }

        public int IdleClassCount { get; private set; }

        /// <summary>Every runnable entity, the running one included.</summary>
        public int Count => Fair.Count + RealTimeCount + IdleClassCount;

        /// <summary>For balancing: the fair load, with a nice-0 thread's worth for each other entity.</summary>
        public long Load => Fair.Load + (RealTimeCount + IdleClassCount) * Weights.NiceZeroLoad;

        /// <summary>When a thread last came or went to take turns (<see cref="Placement.FindTurn"/>).</summary>
        public long TurnAt { get; set; }

        /// <summary>Nanoseconds this CPU ran its idle thread.</summary>
        public long IdleTime { get; private set; }

        public void Enqueue(SchedEntity entity, long now)
        {
            entity.Cpu = Cpu;
            switch (entity.Class)
            {
                case SchedClass.Fair:
                    entity.CountedWeight = entity.Weight;
                    entity.Group.AddRunnable(entity.Weight);
                    Fair.Reweight(entity, Weights.Effective(entity.Group.Weight, entity.Weight, entity.Group.RunnableWeight));
                    Fair.Enqueue(entity);
                    // The running entity keeps the CPU through its slice only up to the shortest slice queued
                    // (Linux's PREEMPT_SHORT): a short-slice thread that wakes just behind its share is not
                    // eligible at once, and must not wait out a long slice once it is.
                    if (now + entity.SliceNanoseconds < _protectedUntil)
                        _protectedUntil = now + entity.SliceNanoseconds;
                    break;
                case SchedClass.RealTime:
                    entity.Budget.Unblock(now);
                    LinkLast(ref _realTime, entity);
                    RealTimeCount++;
                    break;
                default:
                    entity.Next = null;
                    entity.Previous = _idleTail;
                    if (_idleTail != null)
                        _idleTail.Next = entity;
                    else
                        _idleHead = entity;
                    _idleTail = entity;
                    entity.IsQueued = true;
                    IdleClassCount++;
                    break;
            }
        }

        /// <summary>Takes an entity off (it blocks, sleeps, exits or moves). Charge the running one first (<see cref="Account"/>).</summary>
        public void Dequeue(SchedEntity entity)
        {
            switch (entity.Class)
            {
                case SchedClass.Fair:
                    Fair.Dequeue(entity);
                    entity.Group.AddRunnable(-entity.CountedWeight);
                    entity.CountedWeight = 0;
                    break;
                case SchedClass.RealTime:
                    Unlink(ref _realTime, entity);
                    RealTimeCount--;
                    break;
                default:
                    if (entity.Previous != null)
                        entity.Previous.Next = entity.Next;
                    else
                        _idleHead = entity.Next;
                    if (entity.Next != null)
                        entity.Next.Previous = entity.Previous;
                    else
                        _idleTail = entity.Previous;
                    entity.Next = entity.Previous = null;
                    entity.IsQueued = false;
                    IdleClassCount--;
                    break;
            }

            if (entity == Current)
                Current = null;
        }

        /// <summary>
        /// Moves a queued entity to another CPU's queue, under both locks. Both are charged first: a thread that had the other CPU to itself makes no
        /// decisions, and would pay for all of that time to the one that comes (#232).
        /// </summary>
        public void MoveTo(RunQueue other, SchedEntity entity, long now)
        {
            Account(now);
            other.Account(now);
            Dequeue(entity);
            other.Enqueue(entity, now);
        }

        /// <summary>Charges the time since the last call to whatever ran: the entity, its group, or the CPU's idle time.</summary>
        public void Account(long now)
        {
            var since = _currentSince;
            var delta = now - since;
            _currentSince = now;
            if (delta <= 0)
                return;

            var current = Current;
            if (current == null)
            {
                IdleTime += delta;
                return;
            }

            current.RunTime += delta;
            current.Group.AddRunTime(delta);
            _sliceUsed += delta;
            switch (current.Class)
            {
                case SchedClass.Fair:
                    if (Fair.Charge(current, delta))
                        _sliceExpired = true;
                    break;
                case SchedClass.RealTime:
                    current.Budget.Charge(delta, since);
                    if (_sliceUsed >= RealTimeSlice(current) || current.Budget.Available(now) == 0)
                        _sliceExpired = true;
                    break;
                default:
                    if (_sliceUsed >= FairQueue.BaseSliceNanoseconds)
                        _sliceExpired = true;
                    break;
            }
        }

        /// <summary>
        /// What should run now (after <see cref="Account"/>): real-time with budget left, then fair, then idle
        /// class; null for the CPU's idle thread. A real-time or idle-class entity whose slice ran out moves to
        /// the back of its list first.
        /// </summary>
        public SchedEntity PickNext(long now)
        {
            var current = Current;
            if (_sliceExpired && current != null && current.IsQueued)
            {
                if (current.Class == SchedClass.RealTime)
                {
                    Unlink(ref _realTime, current);
                    LinkLast(ref _realTime, current);
                }
                else if (current.Class == SchedClass.Idle && IdleClassCount > 1)
                {
                    Dequeue(current);
                    Enqueue(current, now);
                    Current = current;
                }
            }

            SchedEntity best = null;
            for (var e = _realTime; e != null; e = e.Next)
            {
                if (e.Budget.Available(now) > 0 && (best == null || e.Priority > best.Priority))
                    best = e;
            }

            if (best != null)
                return best;
            if (Fair.Count != 0)
                return Fair.Pick(current != null && current.Class == SchedClass.Fair && now < _protectedUntil ? current : null);
            return _idleHead;
        }

        /// <summary>Makes <paramref name="entity"/> (or the idle thread, null) the one running from <paramref name="now"/>.</summary>
        public void SetCurrent(SchedEntity entity, long now)
        {
            if (entity != Current || _sliceExpired)
            {
                _sliceUsed = 0;
                _sliceExpired = false;
            }

            if (Current != null && entity != Current && Current.IsQueued)
                Current.Preemptions++;
            if (entity != Current || _protectedUntil <= now)
                _protectedUntil = entity != null ? now + entity.SliceNanoseconds : 0;
            Current = entity;
            _currentSince = now;
            if (entity != null)
                entity.Cpu = Cpu;
        }

        /// <summary>
        /// Whether <paramref name="woken"/>, just queued here, should take the CPU at once: a higher class, a
        /// higher real-time priority, or (fair) eligible with an earlier deadline and a shorter slice than the
        /// running entity (Linux's PREEMPT_SHORT), which is what lets a latency-sensitive thread in. When it
        /// should, the running entity loses its slice protection, so the next pick is by deadline.
        /// </summary>
        public bool ShouldPreempt(SchedEntity woken)
        {
            var current = Current;
            bool preempt;
            if (current == null)
                preempt = true;
            else if (woken.Class != current.Class)
                preempt = woken.Class < current.Class;
            else if (woken.Class == SchedClass.RealTime)
                preempt = woken.Priority > current.Priority;
            else if (woken.Class == SchedClass.Fair)
                preempt = Fair.Eligible(woken) && woken.Deadline < current.Deadline && woken.SliceNanoseconds < current.SliceNanoseconds;
            else
                preempt = false;

            if (preempt)
                _protectedUntil = 0;
            return preempt;
        }

        /// <summary>
        /// When the CPU must next decide (absolute nanoseconds), or 0 for never: the running entity's slice end
        /// when anything else could run here, a real-time budget's end, and a waiting real-time refill.
        /// </summary>
        public long NextEvent(long now)
        {
            long next = 0;
            var current = Current;
            if (current != null)
            {
                switch (current.Class)
                {
                    case SchedClass.Fair:
                        if (Fair.Count > 1 || RealTimeCount != 0 || IdleClassCount != 0)
                        {
                            var left = FairQueue.Wall(current.Deadline - current.VRuntime, current);
                            next = Earlier(next, now + (left < FairQueue.MinimumSliceNanoseconds ? FairQueue.MinimumSliceNanoseconds : left));
                            if (_protectedUntil > now)
                                next = Earlier(next, _protectedUntil);
                        }

                        break;
                    case SchedClass.RealTime:
                        var available = current.Budget.Available(now);
                        if (current.Budget.IsLimited)
                            next = Earlier(next, now + available);
                        if (RealTimeCount > 1 || Fair.Count != 0)
                            next = Earlier(next, now + RealTimeSlice(current) - _sliceUsed);
                        break;
                    default:
                        if (Count > 1)
                            next = Earlier(next, now + FairQueue.BaseSliceNanoseconds - _sliceUsed);
                        break;
                }
            }

            for (var e = _realTime; e != null; e = e.Next)
            {
                if (e.Budget.IsLimited && e.Budget.Available(now) == 0)
                    next = Earlier(next, e.Budget.NextRefill);
            }

            return next;
        }

        /// <summary>
        /// Recomputes each queued fair entity's effective weight from its group's current runnable total, which
        /// other CPUs change; called at every scheduling decision on this CPU.
        /// </summary>
        public void RefreshWeights()
        {
            for (var e = Fair.First; e != null;)
            {
                var next = e.Next;
                Fair.Reweight(e, Weights.Effective(e.Group.Weight, e.Weight, e.Group.RunnableWeight));
                e = next;
            }

            Fair.Rebase();
        }

        /// <summary>Any queued entity, or null (#101: a CPU that goes gives all of them away).</summary>
        public SchedEntity First => _realTime ?? Fair.First ?? _idleHead;

        /// <summary>
        /// A queued entity another CPU may take: not running, and allowed on <paramref name="cpuBit"/>; fair
        /// first, then idle class. Real-time threads stay where they were placed. With a
        /// <paramref name="loadGap"/>, only a fair entity lighter than the gap, the heaviest such one, since moving
        /// it narrows the gap the most (the gap becomes |gap − 2w|). When it goes from the NUMA node <paramref name="from"/> to
        /// another, <paramref name="to"/> (#103), one that is at home there is preferred to one that is at home on neither, and
        /// that to one that leaves its memory behind.
        /// </summary>
        public SchedEntity FindStealable(ulong cpuBit, long loadGap = 0, int from = -1, int to = -1)
        {
            SchedEntity best = null;
            var bestPull = 0;
            for (var e = Fair.First; e != null; e = e.Next)
            {
                if (e == Current || (e.Affinity & cpuBit) == 0 || (loadGap != 0 && e.EffectiveWeight >= loadGap))
                    continue;
                var pull = Pull(e, from, to);
                if (loadGap == 0 && pull == HomePull)
                    return e;
                if (best == null || pull > bestPull
                    || (loadGap != 0 && pull == bestPull && Closer(e.EffectiveWeight, best.EffectiveWeight, loadGap)))
                {
                    best = e;
                    bestPull = pull;
                }
            }

            if (loadGap != 0 || best != null)
                return best;

            for (var e = _idleHead; e != null; e = e.Next)
            {
                if (e != Current && (e.Affinity & cpuBit) != 0)
                    return e;
            }

            return null;
        }

        /// <summary>
        /// The fair entity to give away so that another CPU, lighter by <paramref name="gap"/>, takes a turn at the larger load (#232):
        /// the one that has not moved for the longest time, since who came last has shared a CPU before. Null while that one
        /// runs, and for one so heavy that the other CPU would be the worse place.
        /// </summary>
        public SchedEntity FindForTurn(ulong cpuBit, long gap)
        {
            SchedEntity oldest = null;
            for (var e = Fair.First; e != null; e = e.Next)
            {
                if ((e.Affinity & cpuBit) != 0 && e.EffectiveWeight < 2 * gap && (oldest == null || e.TurnAt < oldest.TurnAt))
                    oldest = e;
            }

            return oldest == Current ? null : oldest;
        }

        private const int HomePull = 2;

        // How much speaks for moving it: 2 it goes home, or stays on its node; 1 it is at home on neither; 0 it leaves home.
        private static int Pull(SchedEntity entity, int from, int to)
        {
            var home = entity.Group == null ? -1 : entity.Group.HomeNode;
            return from == to || home == to ? HomePull : home == from ? 0 : 1;
        }

        // Which weight leaves the smaller gap after the move: |gap − 2w|.
        private static bool Closer(long candidate, long current, long gap)
        {
            var a = gap - 2 * candidate;
            var b = gap - 2 * current;
            return (a < 0 ? -a : a) < (b < 0 ? -b : b);
        }

        private static long RealTimeSlice(SchedEntity entity) =>
            entity.Budget.Budget != 0 && !entity.Budget.IsLimited ? entity.Budget.Budget : RealTimeSliceNanoseconds;

        private static long Earlier(long a, long b) => a == 0 || b < a ? b : a;

        private static void LinkLast(ref SchedEntity head, SchedEntity entity)
        {
            entity.Next = null;
            entity.IsQueued = true;
            if (head == null)
            {
                entity.Previous = null;
                head = entity;
                return;
            }

            var tail = head;
            while (tail.Next != null)
                tail = tail.Next;
            tail.Next = entity;
            entity.Previous = tail;
        }

        private static void Unlink(ref SchedEntity head, SchedEntity entity)
        {
            if (entity.Previous != null)
                entity.Previous.Next = entity.Next;
            else
                head = entity.Next;
            if (entity.Next != null)
                entity.Next.Previous = entity.Previous;
            entity.Next = entity.Previous = null;
            entity.IsQueued = false;
        }
    }
}
