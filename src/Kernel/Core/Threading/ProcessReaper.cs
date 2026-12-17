using DotKernel.Core.Sync;

namespace DotKernel.Core.Threading
{
    /// <summary>
    /// Reclaims processes whose last thread has gone, and gives up exited threads' own references (#115): a kernel thread,
    /// because both can close capabilities and destroy address spaces, which waits for other CPUs and must not happen in
    /// FinishSwitch, where the ends are noticed.
    /// </summary>
    internal static unsafe class ProcessReaper
    {
        private static SpinLock s_lock;
        private static Process s_head;
        private static KernelThread s_threads;
        private static bool s_busy;
        private const long IdlePollNanoseconds = 1_000_000;
        private static KernelThread s_thread;

        [KernelAllocates]
        public static void Start()
        {
            s_thread = Scheduler.Create("reaper", &Run, 0);
            Scheduler.Start(s_thread);
        }

        public static void Enqueue(Process process)
        {
            var state = SpinLock.Acquire(ref s_lock);
            process.NextDead = s_head;
            s_head = process;
            SpinLock.Release(ref s_lock, state);
            if (s_thread != null)
                Scheduler.Wake(s_thread);
        }

        /// <summary>Gives up the reference a started thread holds on itself, from the reaper (FinishSwitch, once its stack is freed).</summary>
        public static void ReleaseLater(KernelThread thread)
        {
            var state = SpinLock.Acquire(ref s_lock);
            thread.NextDead = s_threads;
            s_threads = thread;
            SpinLock.Release(ref s_lock, state);
            if (s_thread != null)
                Scheduler.Wake(s_thread);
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
                else
                {
                    Scheduler.Block();
                }
            }
        }

        /// <summary>
        /// Waits until everything queued so far has been reclaimed or released: for tests that count free frames after a
        /// process ends (UserProgram.Wait). Polls; never from the reaper itself.
        /// </summary>
        public static void WaitIdle()
        {
            while (true)
            {
                var state = SpinLock.Acquire(ref s_lock);
                var idle = s_head == null && s_threads == null && !s_busy;
                SpinLock.Release(ref s_lock, state);
                if (idle)
                    return;
                Scheduler.Sleep(IdlePollNanoseconds);
            }
        }
    }
}
