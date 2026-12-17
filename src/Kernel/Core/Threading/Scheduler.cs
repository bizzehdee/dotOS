using System.Runtime.InteropServices;
using DotKernel.Core.Debug;
using DotKernel.Core.Mm;
using DotKernel.Core.Sync;

namespace DotKernel.Core.Threading
{
    /// <summary>
    /// Runs kernel threads on one CPU, round-robin (#23). SMP makes it per-CPU (#24) and the fair scheduler
    /// replaces the policy behind the same calls (#26).
    /// </summary>
    /// <remarks>
    /// Every switch happens with <c>s_lock</c> held and interrupts masked, and the thread that resumes
    /// releases the lock: in <see cref="Yield"/> or <see cref="PreemptIfRequested"/> after its own switch
    /// returns, or in <c>dk_thread_entry</c> when it runs for the first time. An exited thread cannot free
    /// the stack it runs on, so the next thread to run frees it (<see cref="FinishSwitch"/>).
    /// </remarks>
    internal static unsafe class Scheduler
    {
        private static SpinLock s_lock;
        private static KernelThread s_current;
        private static KernelThread s_readyHead;
        private static KernelThread s_readyTail;
        private static KernelThread s_exited;
        private static bool s_preemptRequested;

        public static bool Ready => s_current != null;

        public static KernelThread Current => s_current;

        /// <summary>Makes the boot context thread 0, on the boot stack. After the heap.</summary>
        [KernelAllocates]
        public static void Initialise()
        {
            var boot = new KernelThread("boot");
            boot.State = ThreadState.Running;
            s_current = boot;
        }

        /// <summary>A thread that will run <paramref name="start"/>(<paramref name="argument"/>) once started.</summary>
        [KernelAllocates]
        public static KernelThread Create(string name, delegate*<nint, void> start, nint argument)
        {
            var thread = new KernelThread(name);
            thread.Start = start;
            thread.Argument = argument;
            thread.StackBase = KernelStacks.Allocate();
            thread.SavedStackPointer = HalContext.PrepareStack(thread.StackBase + KernelStacks.StackBytes);
            return thread;
        }

        public static void Start(KernelThread thread)
        {
            var state = SpinLock.Acquire(ref s_lock);
            Enqueue(thread);
            SpinLock.Release(ref s_lock, state);
        }

        /// <summary>Lets the next ready thread run, if there is one; this one goes to the back of the queue.</summary>
        public static void Yield()
        {
            var state = SpinLock.Acquire(ref s_lock);
            if (s_readyHead == null)
            {
                SpinLock.Release(ref s_lock, state);
                return;
            }

            Enqueue(s_current);
            SwitchToNext();
            SpinLock.Release(ref s_lock, state);
            FinishSwitch();
        }

        /// <summary>Waits by yielding until <paramref name="thread"/> has exited and its stack is freed, then frees it.</summary>
        public static void Join(KernelThread thread)
        {
            while (true)
            {
                var state = SpinLock.Acquire(ref s_lock);
                var done = thread.State == ThreadState.Exited && thread.StackBase == 0;
                SpinLock.Release(ref s_lock, state);
                if (done)
                    break;
                Yield();
            }

            Kernel.Free(thread);
        }

        /// <summary>From the timer interrupt, interrupts masked: asks for a switch if another thread is ready.</summary>
        public static void OnTick()
        {
            if (s_current == null)
                return;
            SpinLock.AcquireMasked(ref s_lock);
            if (s_readyHead != null)
                s_preemptRequested = true;
            SpinLock.ReleaseMasked(ref s_lock);
        }

        /// <summary>
        /// At the end of an interrupt, after the controller's end-of-interrupt: switches out the running
        /// thread if the tick asked for it. It resumes here, and returns from the interrupt, when its turn comes.
        /// </summary>
        public static void PreemptIfRequested()
        {
            if (!s_preemptRequested)
                return;

            SpinLock.AcquireMasked(ref s_lock);
            s_preemptRequested = false;
            if (s_readyHead == null)
            {
                SpinLock.ReleaseMasked(ref s_lock);
                return;
            }

            s_current.Preemptions++;
            Enqueue(s_current);
            SwitchToNext();
            SpinLock.ReleaseMasked(ref s_lock);
            FinishSwitch();
        }

        // Called by a thread whose start function returned. Never returns.
        private static void Exit()
        {
            SpinLock.Acquire(ref s_lock);
            if (s_readyHead == null)
                Panic.Now("the last runnable thread exited");
            s_current.State = ThreadState.Exited;
            s_exited = s_current;
            SwitchToNext();
            Panic.Now("an exited thread was resumed");
        }

        // With s_lock held and interrupts masked.
        private static void SwitchToNext()
        {
            var next = s_readyHead;
            s_readyHead = next.Next;
            if (s_readyHead == null)
                s_readyTail = null;
            next.Next = null;

            var previous = s_current;
            next.State = ThreadState.Running;
            s_current = next;
            s_preemptRequested = false;
            fixed (ulong* save = &previous.SavedStackPointer)
                HalContext.Switch(save, next.SavedStackPointer);
        }

        // In the thread that resumes, after it released s_lock: frees the stack of a thread that exited.
        private static void FinishSwitch()
        {
            var state = SpinLock.Acquire(ref s_lock);
            var exited = s_exited;
            s_exited = null;
            SpinLock.Release(ref s_lock, state);
            if (exited == null)
                return;

            KernelStacks.Free(exited.StackBase);
            state = SpinLock.Acquire(ref s_lock);
            exited.StackBase = 0;
            SpinLock.Release(ref s_lock, state);
        }

        private static void Enqueue(KernelThread thread)
        {
            thread.State = ThreadState.Ready;
            thread.Next = null;
            if (s_readyTail == null)
                s_readyHead = thread;
            else
                s_readyTail.Next = thread;
            s_readyTail = thread;
        }

        // Where a new thread's first switch lands (each Hal/<Arch>/Context.S trampoline calls it): the switch
        // into it held s_lock with interrupts masked.
        [UnmanagedCallersOnly(EntryPoint = "dk_thread_entry")]
        private static void ThreadEntry()
        {
            SpinLock.ReleaseMasked(ref s_lock);
            FinishSwitch();
            HalCpu.EnableInterrupts();
            var thread = s_current;
            thread.Start(thread.Argument);
            Exit();
        }
    }
}
