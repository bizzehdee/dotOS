using DotKernel.Core.Sync;

namespace DotKernel.Core.Threading
{
    /// <summary>
    /// Reclaims processes whose last thread has gone, and gives up exited threads' own references (#115): a kernel thread,
    /// because both can close capabilities and destroy address spaces, which waits for other CPUs and must not happen in
    /// FinishSwitch, where the ends are noticed. It also ends the waits of killed processes' threads (#40), every
    /// <see cref="IdlePollNanoseconds"/> until each process's last thread has gone: an entity between two threads, or a
    /// thread on its way to block, is caught on a later pass.
    /// </summary>
    internal static unsafe class ProcessReaper
    {
        private static SpinLock s_lock;
        private static Process s_head;
        private static Process s_killed;
        private static KernelThread s_threads;
        private static bool s_busy;
        private static bool s_endingKilled;
        private const long IdlePollNanoseconds = 1_000_000;
        private static KernelThread s_thread;

        [KernelAllocates]
        public static void Start()
        {
            s_thread = Scheduler.Create("reaper", &Run, 0);
            Scheduler.Start(s_thread);
        }

        /// <summary>From FinishSwitch: its last thread has gone.</summary>
        public static void Enqueue(Process process)
        {
            var state = SpinLock.Acquire(ref s_lock);
            process.NextDead = s_head;
            s_head = process;
            SpinLock.Release(ref s_lock, state);
            if (s_thread != null)
                Scheduler.WakeWithoutSwitch(s_thread);
        }

        /// <summary>From <see cref="Process.Kill"/>: holds a reference on it until its last thread has gone.</summary>
        public static void Kill(Process process)
        {
            process.AddReference();
            var state = SpinLock.Acquire(ref s_lock);
            process.NextKilled = s_killed;
            s_killed = process;
            SpinLock.Release(ref s_lock, state);
            if (s_thread != null)
                Scheduler.WakeWithoutSwitch(s_thread);
        }

        /// <summary>Gives up the reference a started thread holds on itself, from the reaper (FinishSwitch, once its stack is freed).</summary>
        public static void ReleaseLater(KernelThread thread)
        {
            var state = SpinLock.Acquire(ref s_lock);
            thread.NextDead = s_threads;
            s_threads = thread;
            SpinLock.Release(ref s_lock, state);
            if (s_thread != null)
                Scheduler.WakeWithoutSwitch(s_thread);
        }

        // Processes first, so a thread's reference keeps its process until the process is reclaimed.
        private static void Run(nint unused)
        {
            while (true)
            {
                var state = SpinLock.Acquire(ref s_lock);
                var process = s_head;
                KernelThread thread = null;
                if (process != null)
                {
                    s_head = process.NextDead;
                }
                else
                {
                    thread = s_threads;
                    if (thread != null)
                        s_threads = thread.NextDead;
                }

                s_busy = process != null || thread != null;
                SpinLock.Release(ref s_lock, state);
                if (process != null)
                {
                    process.NextDead = null;
                    process.Reclaim();
                }
                else if (thread != null)
                {
                    thread.NextDead = null;
                    thread.Release();
                }
                else if (EndKilledWaits())
                {
                    Scheduler.Sleep(IdlePollNanoseconds);
                }
                else
                {
                    Scheduler.Block();
                }
            }
        }

        // One pass over the killed processes: drops those whose last thread has gone, ends the others' threads' waits. Whether
        // any is left for another pass.
        private static bool EndKilledWaits()
        {
            var state = SpinLock.Acquire(ref s_lock);
            var process = s_killed;
            s_killed = null;
            s_endingKilled = process != null;      // WaitIdle waits for this pass's releases too (#122)
            SpinLock.Release(ref s_lock, state);

            var left = false;
            while (process != null)
            {
                var next = process.NextKilled;
                process.NextKilled = null;
                if (process.IsDying)
                {
                    process.Release();
                }
                else
                {
                    process.EndWaits();
                    state = SpinLock.Acquire(ref s_lock);
                    process.NextKilled = s_killed;
                    s_killed = process;
                    SpinLock.Release(ref s_lock, state);
                    left = true;
                }

                process = next;
            }

            state = SpinLock.Acquire(ref s_lock);
            s_endingKilled = false;
            SpinLock.Release(ref s_lock, state);
            return left;
        }

        /// <summary>
        /// Waits until everything queued so far has been reclaimed or released: for tests that count free frames after a
        /// process ends (UserProgram.Wait). That includes the killed list, whose reference on a killed process is released
        /// in a later pass than its reclaim (#122): until then its table, quota and address-space object, and the slab pages
        /// they fill, are still allocated. Polls; never from the reaper itself.
        /// </summary>
        public static void WaitIdle()
        {
            while (true)
            {
                var state = SpinLock.Acquire(ref s_lock);
                var idle = s_head == null && s_threads == null && !s_busy && s_killed == null && !s_endingKilled;
                SpinLock.Release(ref s_lock, state);
                if (idle)
                    return;
                Scheduler.Sleep(IdlePollNanoseconds);
            }
        }
    }
}
