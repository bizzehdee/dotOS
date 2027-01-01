using System;
using System.Collections.Generic;

namespace Internal.Runtime.Threading
{
    /// <summary>Goes to the <see cref="Pool"/> at a certain time.</summary>
    internal abstract class TimedWork : Work
    {
        internal const int NotWaiting = -1;

        internal ulong Due;

        /// <summary>Its place among the <see cref="Timers"/>.</summary>
        internal int Place = NotWaiting;
    }

    /// <summary>What waits for a time (#231): a heap with the next one first, and one thread that sleeps until then. It ends when there was nothing for a while.</summary>
    internal static class Timers
    {
        private const ulong IdleNanoseconds = 5_000_000_000;

        private static readonly List<TimedWork> s_heap = new List<TimedWork>();
        private static Gate s_gate;
        private static int s_changed;
        private static bool s_isRunning;

        public static void Add(TimedWork work, ulong milliseconds)
        {
            work.Due = Host.Now() + milliseconds * 1_000_000;
            var starts = false;
            s_gate.Enter();
            try
            {
                work.Place = s_heap.Count;
                s_heap.Add(work);
                Up(work.Place);
                if (work.Place == 0)
                    s_changed++;
                starts = !s_isRunning;
                s_isRunning = true;
            }
            finally
            {
                s_gate.Exit();
            }

            if (!starts)
            {
                Host.Wake(ref s_changed, 1);
                return;
            }

            if (Host.StartBackground(Run))
                return;
            s_gate.Enter();
            s_isRunning = false;
            s_gate.Exit();
            Remove(work);
            throw new OutOfMemoryException("no thread for a timer");
        }

        /// <summary>False when its time has come already.</summary>
        public static bool Remove(TimedWork work)
        {
            s_gate.Enter();
            var place = work.Place;
            if (place != TimedWork.NotWaiting)
                RemoveAt(place);
            s_gate.Exit();
            return place != TimedWork.NotWaiting;
        }

        private static void Run()
        {
            while (true)
            {
                s_gate.Enter();
                var seen = s_changed;
                var isEmpty = s_heap.Count == 0;
                var now = Host.Now();
                TimedWork due = null;
                var wait = IdleNanoseconds;
                if (!isEmpty)
                {
                    if (s_heap[0].Due <= now)
                    {
                        due = s_heap[0];
                        RemoveAt(0);
                    }
                    else
                    {
                        wait = s_heap[0].Due - now;
                    }
                }

                s_gate.Exit();
                if (due != null)
                {
                    Pool.Queue(due);
                    continue;
                }

                if (Host.SleepOn(ref s_changed, seen, wait) || !isEmpty)
                    continue;
                s_gate.Enter();
                var ends = s_heap.Count == 0;
                s_isRunning = !ends;
                s_gate.Exit();
                if (ends)
                    return;
            }
        }

        private static void RemoveAt(int place)
        {
            var last = s_heap.Count - 1;
            s_heap[place].Place = TimedWork.NotWaiting;
            var moved = s_heap[last];
            s_heap.RemoveAt(last);
            if (place == last)
                return;
            Put(moved, place);
            Up(place);
            Down(moved.Place);
        }

        private static void Put(TimedWork work, int place)
        {
            s_heap[place] = work;
            work.Place = place;
        }

        private static void Up(int place)
        {
            var work = s_heap[place];
            while (place != 0 && s_heap[(place - 1) / 2].Due > work.Due)
            {
                Put(s_heap[(place - 1) / 2], place);
                place = (place - 1) / 2;
            }

            Put(work, place);
        }

        private static void Down(int place)
        {
            var work = s_heap[place];
            while (true)
            {
                var child = place * 2 + 1;
                if (child >= s_heap.Count)
                    break;
                if (child + 1 < s_heap.Count && s_heap[child + 1].Due < s_heap[child].Due)
                    child++;
                if (s_heap[child].Due >= work.Due)
                    break;
                Put(s_heap[child], place);
                place = child;
            }

            Put(work, place);
        }
    }
}
