namespace DotKernel.Core.Sched
{
    /// <summary>
    /// A real-time thread's budget per period (plan §21, 2026-12-17), as a seL4 MCS scheduling context
    /// keeps it: a queue of refills <c>{ time, amount }</c> whose amounts always add up to the budget. Time used
    /// from the head refill comes back one period after that refill became usable, so no window of one period
    /// ever sees more than the budget used (a sporadic server). Budget equal to period means no limit: the
    /// budget is then only the round-robin slice.
    /// </summary>
    internal unsafe struct RtBudget
    {
        public const int MaxRefills = 8;
        public const long Unlimited = 0x7FFF_FFFF_FFFF_FFFF;

        private fixed long _time[MaxRefills];
        private fixed long _amount[MaxRefills];
        private int _head;
        private int _count;

        public long Budget { get; private set; }

        public long Period { get; private set; }

        /// <summary>Whether a budget was set at all; a real-time thread without one is not limited.</summary>
        public bool IsLimited => Budget != 0 && Budget < Period;

        /// <summary>Sets the budget and period, the whole budget usable from <paramref name="now"/>.</summary>
        public void Configure(long budget, long period, long now)
        {
            Budget = budget;
            Period = period;
            _head = 0;
            _count = 1;
            _time[0] = now;
            _amount[0] = budget;
        }

        /// <summary>How long it may run from <paramref name="now"/>; 0 while it waits for its next refill.</summary>
        public long Available(long now)
        {
            if (!IsLimited)
                return Budget != 0 ? Budget : Unlimited;
            return _count != 0 && _time[_head] <= now ? _amount[_head] : 0;
        }

        /// <summary>When the next refill becomes usable (the head's time).</summary>
        public long NextRefill => _count != 0 ? _time[_head] : 0;

        /// <summary>
        /// Charges <paramref name="used"/> nanoseconds run from <paramref name="start"/>. Each refill is consumed
        /// from when it was really first used (its time, or later if the thread waited for the CPU), and what was
        /// used of it comes back one period after that, so every nanosecond returns exactly a period after it was
        /// spent: no window of one period can see more than the budget.
        /// </summary>
        public void Charge(long used, long start)
        {
            if (!IsLimited || used <= 0)
                return;
            var cursor = start;
            while (used > 0 && _count != 0)
            {
                var begin = _time[_head] > cursor ? _time[_head] : cursor;
                var amount = _amount[_head];
                if (used >= amount)
                {
                    Pop();
                    Schedule(begin + Period, amount);
                    used -= amount;
                    cursor = begin + amount;
                }
                else
                {
                    _amount[_head] = amount - used;
                    _time[_head] = begin + used;
                    Schedule(begin + Period, used);
                    used = 0;
                }
            }
        }

        /// <summary>
        /// A thread that was not running becomes runnable at <paramref name="now"/>: a ready head refill starts
        /// now, and refills that are then due merge into it (seL4's refill_unblock_check).
        /// </summary>
        public void Unblock(long now)
        {
            if (!IsLimited || _count == 0 || _time[_head] > now)
                return;
            _time[_head] = now;
            while (_count > 1)
            {
                var next = (_head + 1) % MaxRefills;
                if (_time[next] > _time[_head] + _amount[_head])
                    break;
                _amount[_head] += _amount[next];
                RemoveAfterHead();
            }
        }

        /// <summary>Σ amounts, which must always be the budget.</summary>
        public long Total
        {
            get
            {
                long total = 0;
                for (var i = 0; i < _count; i++)
                    total += _amount[(_head + i) % MaxRefills];
                return total;
            }
        }

        // A refill at the tail: merged into the tail when they touch, or when the queue is full (then the tail
        // is delayed so it ends where the new one would, as seL4 does).
        private void Schedule(long time, long amount)
        {
            if (_count == 0)
            {
                _head = 0;
                _count = 1;
                _time[0] = time;
                _amount[0] = amount;
                return;
            }

            var tail = (_head + _count - 1) % MaxRefills;
            if (_time[tail] + _amount[tail] >= time)
            {
                _amount[tail] += amount;
                return;
            }

            if (_count == MaxRefills)
            {
                _time[tail] = time + amount - (_amount[tail] + amount);
                _amount[tail] += amount;
                return;
            }

            var slot = (_head + _count) % MaxRefills;
            _time[slot] = time;
            _amount[slot] = amount;
            _count++;
        }

        private void Pop()
        {
            _head = (_head + 1) % MaxRefills;
            _count--;
        }

        private void RemoveAfterHead()
        {
            for (var i = 1; i < _count - 1; i++)
            {
                var to = (_head + i) % MaxRefills;
                var from = (_head + i + 1) % MaxRefills;
                _time[to] = _time[from];
                _amount[to] = _amount[from];
            }

            _count--;
        }
    }
}
