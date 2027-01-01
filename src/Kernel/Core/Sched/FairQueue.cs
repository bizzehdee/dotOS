#nullable disable

namespace DotKernel.Core.Sched
{
    /// <summary>
    /// One CPU's fair class: EEVDF (Stoica and Abdel-Wahab 1995, in Linux v7.3's form; #26). Every runnable
    /// fair entity, the running one included, is on the list. Each has a virtual runtime that advances by
    /// <c>Δ × NiceZeroLoad / effective weight</c> and a virtual deadline one slice ahead; the queue's virtual
    /// time V is the weight-averaged virtual runtime. The next to run is the eligible entity (virtual runtime
    /// ≤ V, so not ahead of its share) with the earliest deadline; the running one keeps the CPU until its
    /// slice is used up. Virtual times are kept relative to a base so the weighted sum never overflows.
    /// </summary>
    internal sealed class FairQueue
    {
        public const long BaseSliceNanoseconds = 3_000_000;
        public const long MinimumSliceNanoseconds = 100_000;
        public const long MaximumSliceNanoseconds = 100_000_000;

        private SchedEntity _head;
        private long _base;
        private long _weightedKeys;      // Σ (v − base) × average weight
        private long _totalWeight;       // Σ average weight
        private long _largestSlice;

        public int Count { get; private set; }

        /// <summary>Σ effective (fixed-point) weights: this queue's load, for balancing.</summary>
        public long Load { get; private set; }

        public SchedEntity First => _head;

        /// <summary>The queue's virtual time V, rounded down so that an entity at V is always eligible.</summary>
        public long VirtualTime
        {
            get
            {
                if (_totalWeight == 0)
                    return _base;
                var average = _weightedKeys / _totalWeight;
                if (_weightedKeys < 0 && average * _totalWeight != _weightedKeys)
                    average--;
                return _base + average;
            }
        }

        /// <summary>
        /// Adds a runnable entity. A newly started one starts at V with half a deadline (so it runs soon); one
        /// coming back keeps its lag from when it left, inflated so that adding it does not shrink it. Alone on
        /// the queue, lag means nothing and is dropped.
        /// </summary>
        public void Enqueue(SchedEntity entity)
        {
            var slice = Virtual(entity.SliceNanoseconds, entity);
            var v = VirtualTime;
            if (!entity.HasRun)
            {
                entity.VRuntime = v;
                entity.Deadline = v + slice / 2;
                entity.HasRun = true;
            }
            else if (_totalWeight == 0)
            {
                entity.VRuntime = v;
                entity.Deadline = v + slice;
            }
            else
            {
                var lag = entity.VLag * (_totalWeight + entity.AverageWeight) / _totalWeight;
                entity.VRuntime = v - lag;
                entity.Deadline = entity.VRuntime + slice;
            }

            Link(entity);
        }

        /// <summary>Removes an entity, keeping its lag, clamped to the largest slice queued plus a base slice.</summary>
        public void Dequeue(SchedEntity entity)
        {
            var limit = Virtual(_largestSlice + BaseSliceNanoseconds, entity);
            var lag = VirtualTime - entity.VRuntime;
            entity.VLag = lag > limit ? limit : lag < -limit ? -limit : lag;
            Unlink(entity);
        }

        /// <summary>
        /// Charges <paramref name="nanoseconds"/> of running to <paramref name="entity"/>. True when that used up
        /// its slice: its deadline then moves a slice past where it is, and another may now be picked.
        /// </summary>
        public bool Charge(SchedEntity entity, long nanoseconds)
        {
            var advance = Virtual(nanoseconds, entity);
            entity.VRuntime += advance;
            _weightedKeys += advance * entity.AverageWeight;
            if (entity.VRuntime < entity.Deadline)
                return false;
            entity.Deadline = entity.VRuntime + Virtual(entity.SliceNanoseconds, entity);
            return true;
        }

        /// <summary>Gives up the rest of a slice: the deadline moves a whole slice on, behind anyone eligible.</summary>
        public void Yield(SchedEntity entity) => entity.Deadline += Virtual(entity.SliceNanoseconds, entity);

        /// <summary>
        /// The entity to run: <paramref name="protectedCurrent"/>, when given, while it is eligible and inside its
        /// slice (Linux's RUN_TO_PARITY); otherwise the eligible one with the earliest deadline. Null when the
        /// queue is empty.
        /// </summary>
        public SchedEntity Pick(SchedEntity protectedCurrent)
        {
            var current = protectedCurrent;
            if (current != null && current.IsQueued && Eligible(current) && current.VRuntime < current.Deadline)
                return current;

            SchedEntity best = null;
            SchedEntity lowest = null;
            for (var e = _head; e != null; e = e.Next)
            {
                if (lowest == null || e.VRuntime < lowest.VRuntime)
                    lowest = e;
                if (Eligible(e) && (best == null || e.Deadline < best.Deadline))
                    best = e;
            }

            // V is the weighted average, so the entity furthest behind is always eligible; this only guards
            // against rounding.
            return best ?? lowest;
        }

        /// <summary>Whether <paramref name="entity"/> has not run ahead of its share: Σ (v_j − base)·w_j ≥ (v − base)·Σ w_j.</summary>
        public bool Eligible(SchedEntity entity) => _weightedKeys >= (entity.VRuntime - _base) * _totalWeight;

        /// <summary>
        /// Sets an entity's effective weight, keeping its lag in real time: V does not move, and the virtual
        /// lag and the deadline's distance scale by old / new weight.
        /// </summary>
        public void Reweight(SchedEntity entity, long effectiveWeight)
        {
            if (effectiveWeight == entity.EffectiveWeight)
                return;
            if (!entity.IsQueued)
            {
                // What it is owed stays the same in real time (#232): alone again in its group it weighs many times as much.
                if (entity.EffectiveWeight != 0)
                    entity.VLag = entity.VLag * entity.EffectiveWeight / effectiveWeight;
                SetWeight(entity, effectiveWeight);
                return;
            }

            var v = VirtualTime;
            var lag = v - entity.VRuntime;
            var ahead = entity.Deadline - entity.VRuntime;
            var old = entity.EffectiveWeight;
            Unlink(entity);
            SetWeight(entity, effectiveWeight);
            entity.VRuntime = v - lag * old / effectiveWeight;
            entity.Deadline = entity.VRuntime + ahead * old / effectiveWeight;
            Link(entity);
        }

        /// <summary>Moves the base to V, so the keys stay small; V itself does not change.</summary>
        public void Rebase()
        {
            var v = VirtualTime;
            _weightedKeys -= (v - _base) * _totalWeight;
            _base = v;
        }

        /// <summary>Wall nanoseconds as virtual time for <paramref name="entity"/>'s weight.</summary>
        public static long Virtual(long nanoseconds, SchedEntity entity) =>
            nanoseconds * Weights.NiceZeroLoad / (entity.EffectiveWeight == 0 ? Weights.NiceZeroLoad : entity.EffectiveWeight);

        /// <summary>Virtual time as wall nanoseconds for <paramref name="entity"/>'s weight.</summary>
        public static long Wall(long virtualNanoseconds, SchedEntity entity) =>
            virtualNanoseconds * (entity.EffectiveWeight == 0 ? Weights.NiceZeroLoad : entity.EffectiveWeight) / Weights.NiceZeroLoad;

        private static void SetWeight(SchedEntity entity, long effectiveWeight)
        {
            entity.EffectiveWeight = effectiveWeight;
            var average = effectiveWeight >> Weights.LoadShift;
            entity.AverageWeight = average < Weights.MinimumAverage ? Weights.MinimumAverage : average;
        }

        private void Link(SchedEntity entity)
        {
            if (entity.AverageWeight == 0)
                SetWeight(entity, entity.EffectiveWeight == 0 ? Weights.NiceZeroLoad : entity.EffectiveWeight);
            entity.Previous = null;
            entity.Next = _head;
            if (_head != null)
                _head.Previous = entity;
            _head = entity;
            entity.IsQueued = true;
            Count++;
            Load += entity.EffectiveWeight;
            _weightedKeys += (entity.VRuntime - _base) * entity.AverageWeight;
            _totalWeight += entity.AverageWeight;
            if (entity.SliceNanoseconds > _largestSlice)
                _largestSlice = entity.SliceNanoseconds;
        }

        private void Unlink(SchedEntity entity)
        {
            if (entity.Previous != null)
                entity.Previous.Next = entity.Next;
            else
                _head = entity.Next;
            if (entity.Next != null)
                entity.Next.Previous = entity.Previous;
            entity.Next = entity.Previous = null;
            entity.IsQueued = false;
            Count--;
            Load -= entity.EffectiveWeight;
            _weightedKeys -= (entity.VRuntime - _base) * entity.AverageWeight;
            _totalWeight -= entity.AverageWeight;
            if (Count == 0)
            {
                _largestSlice = 0;
                _weightedKeys = 0;
                _totalWeight = 0;
            }
        }
    }
}
