using System;
using System.Threading;

namespace Internal.Runtime.Threading
{
    /// <summary>Something for a thread of the <see cref="Pool"/>. It is its own place in the queue, so that handing it in takes no memory and cannot fail.</summary>
    internal abstract class Work
    {
        internal Work NextWork;

        internal abstract void Execute();
    }

    /// <summary>
    /// The threads that tasks run on (#231): one for each CPU, started when there is something to do, and one more for each that waits for a task. One that had nothing to do for a while
    /// ends. When no thread can be started and none is left to do it, work runs on the thread that hands it in or waits.
    /// </summary>
    internal static class Pool
    {
        private const ulong IdleNanoseconds = 5_000_000_000;
        private const ulong RefusedNanoseconds = 100_000_000;       // no other attempt for that long: each costs a collection

        private static Gate s_gate;
        private static Work s_first;
        private static Work s_last;
        private static int s_threads;
        private static int s_blocked;                               // of those
        private static int s_idle;                                  // of those
        private static int s_signal;                                // changes when an idle one has to look again
        private static ulong s_refusedUntil;

        [ThreadStatic]
        private static bool t_isMine;

        [ThreadStatic]
        private static bool t_isDraining;

        /// <summary>Whether this thread is one of the pool.</summary>
        public static bool IsMine => t_isMine;

        public static void Queue(Work work)
        {
            work.NextWork = null;
            s_gate.Enter();
            if (s_last == null)
                s_first = work;
            else
                s_last.NextWork = work;
            s_last = work;
            var wakes = s_idle != 0;
            if (wakes)
                s_signal++;
            var starts = !wakes && Reserve();
            s_gate.Exit();

            if (wakes)
                Host.Wake(ref s_signal, 1);
            else if (!starts || !Start())
                DrainIfNobodyElse();
        }

        /// <summary>Before a thread sleeps until somebody else has done something. Gives what <see cref="EndWait"/> wants back.</summary>
        public static bool BeginWait()
        {
            if (!t_isMine)
                return false;
            s_gate.Enter();
            s_blocked++;
            var starts = s_first != null && s_idle == 0 && Reserve();
            s_gate.Exit();
            if (!starts || !Start())
                DrainIfNobodyElse();
            return true;
        }

        public static void EndWait(bool began)
        {
            if (!began)
                return;
            s_gate.Enter();
            s_blocked--;
            s_gate.Exit();
        }

        // Under the gate: room for one more thread is taken, which Start then fills.
        private static bool Reserve()
        {
            if (s_threads - s_blocked >= Environment.ProcessorCount)
                return false;
            if (s_refusedUntil != 0)
            {
                if (Host.Now() < s_refusedUntil)
                    return false;
                s_refusedUntil = 0;
            }

            s_threads++;
            return true;
        }

        private static bool Start()
        {
            if (Host.StartBackground(Run))
                return true;
            s_gate.Enter();
            s_threads--;
            s_refusedUntil = Host.Now() + RefusedNanoseconds;
            s_gate.Exit();
            return false;
        }

        private static void Run()
        {
            t_isMine = true;
            while (true)
            {
                s_gate.Enter();
                // More than there should be, after some have waited.
                if (s_threads - s_blocked > Environment.ProcessorCount)
                    break;
                var work = Take();
                if (work != null)
                {
                    var starts = s_first != null && s_idle == 0 && Reserve();
                    s_gate.Exit();
                    if (starts)
                        Start();
                    work.Execute();
                    continue;
                }

                s_idle++;
                var seen = s_signal;
                s_gate.Exit();
                var isWoken = Host.SleepOn(ref s_signal, seen, IdleNanoseconds);
                s_gate.Enter();
                s_idle--;
                if (!isWoken && s_first == null)
                    break;
                s_gate.Exit();
            }

            s_threads--;
            s_gate.Exit();
        }

        private static Work Take()
        {
            var work = s_first;
            if (work == null)
                return null;
            s_first = work.NextWork;
            work.NextWork = null;
            if (s_first == null)
                s_last = null;
            return work;
        }

        // Every thread of the pool waits, or there is none, and there can be no more.
        private static void DrainIfNobodyElse()
        {
            if (t_isDraining && !t_isMine)
                return;
            var before = t_isDraining;
            t_isDraining = true;
            try
            {
                while (true)
                {
                    s_gate.Enter();
                    var work = s_threads - s_blocked <= 0 ? Take() : null;
                    s_gate.Exit();
                    if (work == null)
                        return;
                    work.Execute();
                }
            }
            finally
            {
                t_isDraining = before;
            }
        }
    }
}
