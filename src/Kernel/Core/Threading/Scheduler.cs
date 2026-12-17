using System.Runtime.InteropServices;
using DotKernel.Core.Debug;
using DotKernel.Core.Mm;
using DotKernel.Core.Smp;
using DotKernel.Core.Sync;
using DotKernel.Core.Time;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Threading
{
    /// <summary>
    /// Runs kernel threads on every CPU (#23, #24): one ready queue, round-robin, under one lock; each CPU has
    /// its own current thread and an idle thread that runs when the queue is empty. The fair scheduler (#26)
    /// replaces the policy and the single queue behind the same calls.
    /// </summary>
    /// <remarks>
    /// Every switch happens with <c>s_lock</c> held and interrupts masked, and the thread that resumes
    /// releases the lock: in <see cref="Yield"/> or <see cref="PreemptIfRequested"/> after its own switch
    /// returns, or in <c>dk_thread_entry</c> when it runs for the first time. A thread switched out on one CPU
    /// can be picked by another only after that release, so its saved stack pointer is always written first.
    /// An exited thread cannot free the stack it runs on, so the next thread on its CPU frees it
    /// (<see cref="FinishSwitch"/>). A thread becoming ready wakes an idle CPU with the reschedule IPI.
    /// </remarks>
    internal static unsafe class Scheduler
    {
        private static SpinLock s_lock;
        private static KernelThread[] s_current;
        private static KernelThread[] s_idle;
        private static KernelThread[] s_exited;
        private static KernelThread s_readyHead;
        private static KernelThread s_readyTail;

        public static bool Ready => s_current != null;

        /// <summary>The thread that calls it.</summary>
        public static KernelThread Current
        {
            get
            {
                var state = HalCpu.SaveAndDisableInterrupts();
                var current = s_current[Cpus.CurrentIndex];
                HalCpu.RestoreInterrupts(state);
                return current;
            }
        }

        /// <summary>
        /// After per-CPU data: the boot context becomes the boot CPU's current thread, on the boot stack, and
        /// every CPU gets an idle thread.
        /// </summary>
        [KernelAllocates]
        public static void Initialise()
        {
            s_current = new KernelThread[IHalSmp.MaxCpus];
            s_idle = new KernelThread[IHalSmp.MaxCpus];
            s_exited = new KernelThread[IHalSmp.MaxCpus];
            for (var i = 0; i < Cpus.Count; i++)
            {
                var idle = Create("idle", &Idle, i);
                idle.IsIdle = true;
                s_idle[i] = idle;
            }

            var boot = new KernelThread("boot");
            boot.State = ThreadState.Running;
            var cpu = Cpus.CurrentIndex;
            boot.CpusRunOn = 1UL << cpu;
            s_current[cpu] = boot;
            fixed (LogLine* line = &boot.Line)
                HalCpu.CpuLocal->LogLine = (ulong)line;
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
            var idleCpu = FindIdleCpu(Cpus.CurrentIndex);
            SpinLock.Release(ref s_lock, state);
            if (idleCpu >= 0)
                Ipi.Send(idleCpu, IpiReason.Reschedule);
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

            var cpu = Cpus.CurrentIndex;
            if (!s_current[cpu].IsIdle)
                Enqueue(s_current[cpu]);
            SwitchToNext(cpu);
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
                HalCpu.CpuLocal->PreemptRequested = 1;
            SpinLock.ReleaseMasked(ref s_lock);
        }

        /// <summary>From the reschedule IPI, interrupts masked: switch at the end of this interrupt.</summary>
        public static void RequestPreempt() => HalCpu.CpuLocal->PreemptRequested = 1;

        /// <summary>
        /// At the end of an interrupt, after the controller's end-of-interrupt: switches out the running
        /// thread if the tick or an IPI asked for it. It resumes here, and returns from the interrupt, when its
        /// turn comes.
        /// </summary>
        public static void PreemptIfRequested()
        {
            var local = HalCpu.CpuLocal;
            if (s_current == null || local->PreemptRequested == 0)
                return;

            SpinLock.AcquireMasked(ref s_lock);
            local->PreemptRequested = 0;
            if (s_readyHead == null)
            {
                SpinLock.ReleaseMasked(ref s_lock);
                return;
            }

            var cpu = (int)local->Index;
            var current = s_current[cpu];
            if (!current.IsIdle)
            {
                current.Preemptions++;
                Enqueue(current);
            }

            SwitchToNext(cpu);
            SpinLock.ReleaseMasked(ref s_lock);
            FinishSwitch();
        }

        /// <summary>
        /// On another CPU as it starts, interrupts masked: switches from Limine's stack onto this CPU's idle
        /// thread, which never comes back here.
        /// </summary>
        public static void EnterIdle()
        {
            SpinLock.AcquireMasked(ref s_lock);
            var cpu = Cpus.CurrentIndex;
            var idle = s_idle[cpu];
            idle.State = ThreadState.Running;
            idle.CpusRunOn |= 1UL << cpu;
            s_current[cpu] = idle;
            fixed (LogLine* line = &idle.Line)
                HalCpu.CpuLocal->LogLine = (ulong)line;
            ulong abandoned = 0;
            HalContext.Switch(&abandoned, idle.SavedStackPointer);
            Panic.Now("a CPU came back to its start-up stack");
        }

        // Called by a thread whose start function returned. Never returns.
        private static void Exit()
        {
            SpinLock.Acquire(ref s_lock);
            var cpu = Cpus.CurrentIndex;
            var current = s_current[cpu];
            current.State = ThreadState.Exited;
            s_exited[cpu] = current;
            SwitchToNext(cpu);
            Panic.Now("an exited thread was resumed");
        }

        // Each CPU's idle thread: marks the CPU online, starts its tick, then sleeps until there is work. The
        // queue is checked with interrupts masked, and WaitForInterrupt wakes for one that arrives in between.
        private static void Idle(nint cpu)
        {
            Cpus.MarkOnline();
            if (cpu != Cpus.BootIndex)
                Tick.Start();
            while (true)
            {
                HalCpu.DisableInterrupts();
                SpinLock.AcquireMasked(ref s_lock);
                var work = s_readyHead != null;
                SpinLock.ReleaseMasked(ref s_lock);
                if (work)
                {
                    HalCpu.EnableInterrupts();
                    Yield();
                    continue;
                }

                HalCpu.WaitForInterrupt();
                HalCpu.EnableInterrupts();
            }
        }

        // With s_lock held and interrupts masked: the next ready thread, or this CPU's idle thread.
        private static void SwitchToNext(int cpu)
        {
            var next = s_readyHead;
            if (next != null)
            {
                s_readyHead = next.Next;
                if (s_readyHead == null)
                    s_readyTail = null;
                next.Next = null;
            }
            else
            {
                next = s_idle[cpu];
            }

            var previous = s_current[cpu];
            next.State = ThreadState.Running;
            next.CpusRunOn |= 1UL << cpu;
            s_current[cpu] = next;
            var local = HalCpu.CpuLocal;
            local->PreemptRequested = 0;
            fixed (LogLine* line = &next.Line)
                local->LogLine = (ulong)line;
            fixed (ulong* save = &previous.SavedStackPointer)
                HalContext.Switch(save, next.SavedStackPointer);
        }

        // In the thread that resumes, after it released s_lock: frees the stack of a thread that exited on
        // this CPU. The free waits for a TLB shootdown, so no lock may be held.
        private static void FinishSwitch()
        {
            var state = SpinLock.Acquire(ref s_lock);
            var cpu = Cpus.CurrentIndex;
            var exited = s_exited[cpu];
            s_exited[cpu] = null;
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

        // With s_lock held: an online CPU other than `self` running its idle thread, or -1.
        private static int FindIdleCpu(int self)
        {
            for (var i = 0; i < Cpus.Count; i++)
            {
                if (i != self && s_current[i] != null && s_current[i].IsIdle && Cpus.IsOnline(i))
                    return i;
            }

            return -1;
        }

        // Where a new thread's first switch lands (each Hal/<Arch>/Context.S trampoline calls it): the switch
        // into it held s_lock with interrupts masked.
        [UnmanagedCallersOnly(EntryPoint = "dk_thread_entry")]
        private static void ThreadEntry()
        {
            SpinLock.ReleaseMasked(ref s_lock);
            FinishSwitch();
            HalCpu.EnableInterrupts();
            var thread = Current;
            thread.Start(thread.Argument);
            Exit();
        }
    }
}
