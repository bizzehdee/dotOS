using System.Runtime.InteropServices;
using DotKernel.Core.Debug;
using DotKernel.Core.Interrupts;
using DotKernel.Core.Mm;
using DotKernel.Core.Sched;
using DotKernel.Core.Smp;
using DotKernel.Core.Sync;
using DotKernel.Core.Time;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Threading
{
    /// <summary>
    /// Runs kernel threads on every CPU (#23, #24, #26) with the policy in <c>Core/Sched</c>: per-CPU run queues,
    /// EEVDF fairness between groups and then threads, real-time and idle classes, placement, stealing,
    /// balancing, affinity, sleep and a tickless one-shot timer.
    /// </summary>
    /// <remarks>
    /// Every switch happens with the CPU's lock held and interrupts masked, and the thread that resumes releases
    /// the lock of the CPU it then runs on, which may not be the one it left: after a switch, code re-reads the
    /// current CPU. A thread switched out on one CPU can be taken by another only under that CPU's lock, so its
    /// saved stack pointer is always written first. An exited thread's stack is freed by the next thread on its
    /// CPU, which then wakes whoever joins it. No code waits for another CPU's lock while holding its own except
    /// in CPU-index order or with TryAcquire.
    /// </remarks>
    internal static unsafe class Scheduler
    {
        private const long BalancePeriod = 20_000_000;

        private static CpuSched[] s_cpus;
        private static SpinLock s_joinLock;

        public static bool Ready => s_cpus != null;

        /// <summary>The group kernel threads join unless told otherwise.</summary>
        public static SchedGroup DefaultGroup { get; private set; }

        /// <summary>The thread that calls it.</summary>
        public static KernelThread Current
        {
            get
            {
                var state = HalCpu.SaveAndDisableInterrupts();
                var current = s_cpus[Cpus.CurrentIndex].Current;
                HalCpu.RestoreInterrupts(state);
                return current;
            }
        }

        /// <summary>Nanoseconds CPU <paramref name="cpu"/> has run its idle thread.</summary>
        public static long IdleTime(int cpu)
        {
            var sched = s_cpus[cpu];
            var state = SpinLock.Acquire(ref sched.Lock);
            sched.Queue.Account(Now);
            var idle = sched.Queue.IdleTime;
            SpinLock.Release(ref sched.Lock, state);
            return idle;
        }

        /// <summary>Timer interrupts CPU <paramref name="cpu"/> has taken.</summary>
        public static long TimerInterrupts(int cpu) => s_cpus[cpu].TimerInterrupts;

        private static long Now => InterruptStartup.Available ? (long)Clock.Nanoseconds : 0;

        /// <summary>
        /// After per-CPU data: every CPU's queue and idle thread, and the boot context as the boot CPU's first
        /// thread, on the boot stack, in the default group.
        /// </summary>
        [KernelAllocates]
        public static void Initialise()
        {
            DefaultGroup = new SchedGroup("kernel", Weights.NiceZero);
            s_cpus = new CpuSched[Cpus.Count];
            for (var i = 0; i < Cpus.Count; i++)
            {
                var sched = new CpuSched(i, Cpus.Count);
                sched.Local = Cpus.Local(i);
                var idle = new KernelThread("idle");
                idle.Start = &Idle;
                idle.Argument = i;
                idle.StackBase = KernelStacks.Allocate();
                idle.SavedStackPointer = HalContext.PrepareStack(idle.StackBase + KernelStacks.StackBytes);
                sched.Idle = idle;
                s_cpus[i] = sched;
            }

            var boot = new KernelThread("boot");
            boot.Entity = new SchedEntity(boot, DefaultGroup);
            var cpu = Cpus.CurrentIndex;
            var local = s_cpus[cpu];
            boot.State = ThreadState.Running;
            boot.CpusRunOn = 1UL << cpu;
            local.Current = boot;
            local.Queue.Enqueue(boot.Entity, 0);
            local.Queue.SetCurrent(boot.Entity, 0);
            fixed (LogLine* line = &boot.Line)
                HalCpu.CpuLocal->LogLine = (ulong)line;
        }

        [KernelAllocates]
        public static SchedGroup CreateGroup(string name, uint weight) => new(name, weight);

        /// <summary>A thread that will run <paramref name="start"/>(<paramref name="argument"/>) once started.</summary>
        [KernelAllocates]
        public static KernelThread Create(string name, delegate*<nint, void> start, nint argument, SchedGroup group = null)
        {
            var thread = new KernelThread(name);
            thread.Entity = new SchedEntity(thread, group ?? DefaultGroup);
            thread.Start = start;
            thread.Argument = argument;
            thread.StackBase = KernelStacks.Allocate();
            thread.SavedStackPointer = HalContext.PrepareStack(thread.StackBase + KernelStacks.StackBytes);
            return thread;
        }

        /// <summary>Before <see cref="Start"/>: a real-time thread of <paramref name="priority"/> (0–99), limited to <paramref name="budget"/> per <paramref name="period"/>.</summary>
        public static void SetRealTime(KernelThread thread, int priority, long budget, long period)
        {
            thread.Entity.Class = SchedClass.RealTime;
            thread.Entity.Priority = priority < 0 ? 0 : priority > 99 ? 99 : priority;
            thread.Entity.Budget.Configure(budget, period, Now);
        }

        /// <summary>Before <see cref="Start"/>: runs only when its CPU has nothing else to do.</summary>
        public static void SetIdleClass(KernelThread thread) => thread.Entity.Class = SchedClass.Idle;

        /// <summary>Before <see cref="Start"/>: one bit per CPU it may run on.</summary>
        public static void SetAffinity(KernelThread thread, ulong mask) => thread.Entity.Affinity = mask;

        /// <summary>Before <see cref="Start"/>: its EEVDF request length, 0.1 to 100 ms; shorter means lower latency.</summary>
        public static void SetSlice(KernelThread thread, long nanoseconds) =>
            thread.Entity.SliceNanoseconds = nanoseconds < FairQueue.MinimumSliceNanoseconds ? FairQueue.MinimumSliceNanoseconds
                : nanoseconds > FairQueue.MaximumSliceNanoseconds ? FairQueue.MaximumSliceNanoseconds : nanoseconds;

        public static void Start(KernelThread thread)
        {
            thread.State = ThreadState.Ready;
            Place(thread);
        }

        /// <summary>Gives up the rest of this thread's slice to whoever is eligible.</summary>
        public static void Yield()
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            var local = LockLocal();
            var now = Now;
            local.Queue.Account(now);
            var entity = local.Current.Entity;
            if (entity != null && entity.Class == SchedClass.Fair && entity.IsQueued)
                local.Queue.Fair.Yield(entity);
            Schedule(local, now);
            UnlockAfterSwitch(state);
        }

        /// <summary>Sleeps at least <paramref name="nanoseconds"/>.</summary>
        public static void Sleep(long nanoseconds) => SleepUntil(Now + nanoseconds);

        /// <summary>Sleeps until the clock reads <paramref name="time"/> (nanoseconds).</summary>
        public static void SleepUntil(long time)
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            var local = LockLocal();
            var now = Now;
            var current = local.Current;
            if (time <= now || current.IsIdle)
            {
                SpinLock.ReleaseMasked(ref local.Lock);
                HalCpu.RestoreInterrupts(state);
                return;
            }

            local.Queue.Account(now);
            current.WakeAt = time;
            current.State = ThreadState.Sleeping;
            InsertSleeper(local, current);
            Schedule(local, now);
            UnlockAfterSwitch(state);
        }

        /// <summary>Waits until <see cref="Wake"/>; returns at once if a wake already came.</summary>
        public static void Block()
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            var local = LockLocal();
            var current = local.Current;
            if (current.WakePending)
            {
                current.WakePending = false;
                SpinLock.ReleaseMasked(ref local.Lock);
                HalCpu.RestoreInterrupts(state);
                return;
            }

            var now = Now;
            local.Queue.Account(now);
            current.State = ThreadState.Blocked;
            Schedule(local, now);
            UnlockAfterSwitch(state);
        }

        /// <summary>Makes a blocked or sleeping thread runnable; for a thread not yet blocked, its next <see cref="Block"/> returns at once.</summary>
        public static void Wake(KernelThread thread)
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            var cpu = thread.Entity.Cpu < 0 ? Cpus.CurrentIndex : thread.Entity.Cpu;
            var sched = s_cpus[cpu];
            SpinLock.AcquireMasked(ref sched.Lock);
            var place = false;
            if ((thread.State == ThreadState.Blocked || thread.State == ThreadState.Sleeping) && sched.Current != thread)
            {
                if (thread.State == ThreadState.Sleeping)
                    RemoveSleeper(sched, thread);
                thread.State = ThreadState.Ready;
                place = true;
            }
            else if (thread.State != ThreadState.Exited)
            {
                thread.WakePending = true;
            }

            SpinLock.ReleaseMasked(ref sched.Lock);
            if (place)
                Place(thread);
            HalCpu.RestoreInterrupts(state);
        }

        /// <summary>Waits until <paramref name="thread"/> has exited and its stack is freed, then frees it.</summary>
        public static void Join(KernelThread thread)
        {
            while (true)
            {
                var state = SpinLock.Acquire(ref s_joinLock);
                if (thread.Reaped)
                {
                    SpinLock.Release(ref s_joinLock, state);
                    break;
                }

                thread.Joiner = Current;
                SpinLock.Release(ref s_joinLock, state);
                Block();
            }

            Kernel.Free(thread.Entity);
            Kernel.Free(thread);
        }

        /// <summary>From the timer interrupt, interrupts masked: wakes sleepers that are due, runs the tick, and asks for a switch when a slice or budget ran out.</summary>
        public static void OnTimer()
        {
            if (s_cpus == null)
            {
                Tick.OnTimer(Now);
                return;
            }

            var local = s_cpus[Cpus.CurrentIndex];
            var now = Now;
            var elsewhere = local.WakeElsewhere;
            var elsewhereCount = 0;
            SpinLock.AcquireMasked(ref local.Lock);
            local.TimerInterrupts++;
            local.Queue.Account(now);
            while (local.Sleepers != null && local.Sleepers.WakeAt <= now)
            {
                var sleeper = local.Sleepers;
                local.Sleepers = sleeper.NextSleeper;
                sleeper.NextSleeper = null;
                sleeper.State = ThreadState.Ready;
                if ((sleeper.Entity.Affinity & (1UL << local.Cpu)) != 0)
                {
                    local.Queue.Enqueue(sleeper.Entity, now);
                    local.Queue.ShouldPreempt(sleeper.Entity);
                }
                else if (elsewhereCount < elsewhere.Length)
                {
                    elsewhere[elsewhereCount++] = sleeper;
                }
                else
                {
                    InsertSleeper(local, sleeper);     // past the batch: the next interrupt takes it
                    sleeper.State = ThreadState.Sleeping;
                    break;
                }
            }

            Tick.OnTimer(now);
            var balance = local.Queue.Count >= 2 && now >= local.NextBalance;
            if (balance)
                local.NextBalance = now + BalancePeriod;
            local.Local->PreemptRequested = 1;
            SpinLock.ReleaseMasked(ref local.Lock);

            for (var i = 0; i < elsewhereCount; i++)
            {
                Place(elsewhere[i]);
                elsewhere[i] = null;
            }
            if (balance)
                Balance(local.Cpu, now);
        }

        /// <summary>From the reschedule IPI, interrupts masked: switch at the end of this interrupt.</summary>
        public static void RequestPreempt() => HalCpu.CpuLocal->PreemptRequested = 1;

        /// <summary>
        /// At the end of an interrupt (after the controller's end-of-interrupt), or in thread context after
        /// placing a thread here: decides again if anything asked for it, and switches if another should run.
        /// </summary>
        public static void PreemptIfRequested()
        {
            var cpuLocal = HalCpu.CpuLocal;
            if (s_cpus == null || cpuLocal->PreemptRequested == 0)
                return;

            var state = HalCpu.SaveAndDisableInterrupts();
            var local = LockLocal();
            local.Local->PreemptRequested = 0;
            var now = Now;
            local.Queue.Account(now);
            Schedule(local, now);
            UnlockAfterSwitch(state);
        }

        /// <summary>Re-arms this CPU's timer after something it depends on changed (the tick started or stopped).</summary>
        public static void Rearm()
        {
            if (s_cpus == null)
                return;
            var state = HalCpu.SaveAndDisableInterrupts();
            var local = LockLocal();
            Reprogram(local, Now);
            SpinLock.ReleaseMasked(ref local.Lock);
            HalCpu.RestoreInterrupts(state);
        }

        /// <summary>
        /// On another CPU as it starts, interrupts masked: switches from Limine's stack onto this CPU's idle
        /// thread, which never comes back here.
        /// </summary>
        public static void EnterIdle()
        {
            var local = LockLocal();
            var idle = local.Idle;
            idle.State = ThreadState.Running;
            idle.CpusRunOn |= 1UL << local.Cpu;
            local.Current = idle;
            local.Queue.SetCurrent(null, Now);
            fixed (LogLine* line = &idle.Line)
                local.Local->LogLine = (ulong)line;
            ulong abandoned = 0;
            HalContext.Switch(&abandoned, idle.SavedStackPointer);
            Panic.Now("a CPU came back to its start-up stack");
        }

        // Puts a thread that is on no queue and not running where placement says, and asks that CPU to decide
        // again. Interrupts may be on; no lock is held.
        private static void Place(KernelThread thread)
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            var self = Cpus.CurrentIndex;
            var views = s_cpus[self].Views;
            FillViews(views, refresh: false);
            var target = Placement.Choose(thread.Entity, thread.Entity.Cpu, views);
            var sched = s_cpus[target];
            SpinLock.AcquireMasked(ref sched.Lock);
            var now = Now;
            sched.Queue.Account(now);
            sched.Queue.Enqueue(thread.Entity, now);
            sched.Queue.ShouldPreempt(thread.Entity);
            sched.Local->PreemptRequested = 1;
            SpinLock.ReleaseMasked(ref sched.Lock);
            if (target != self)
                Ipi.Send(target, IpiReason.Reschedule);
            else if (sched.Local->InterruptDepth == 0)
                PreemptIfRequested();
            HalCpu.RestoreInterrupts(state);
        }

        // Called by a thread whose start function returned. Never returns.
        private static void Exit()
        {
            HalCpu.DisableInterrupts();
            var local = LockLocal();
            var now = Now;
            local.Queue.Account(now);
            var current = local.Current;
            current.State = ThreadState.Exited;
            local.Exited = current;
            Schedule(local, now);
            Panic.Now("an exited thread was resumed");
        }

        // With the local lock held, interrupts masked, the queue charged up to `now`: takes a thread that blocked,
        // slept or exited off the queue, picks the next (stealing if nothing is runnable here), re-arms the timer
        // and switches. Returns, possibly on another CPU, with that CPU's lock held.
        private static void Schedule(CpuSched local, long now)
        {
            var previous = local.Current;
            var entity = previous.Entity;
            if (entity != null && entity.IsQueued && previous.State != ThreadState.Running)
                local.Queue.Dequeue(entity);

            local.Queue.RefreshWeights();
            var next = local.Queue.PickNext(now) ?? TrySteal(local, now);
            local.Queue.SetCurrent(next, now);
            Reprogram(local, now);
            var nextThread = next != null ? (KernelThread)next.Owner : local.Idle;
            if (nextThread == previous)
                return;

            if (previous.State == ThreadState.Running)
                previous.State = ThreadState.Ready;
            nextThread.State = ThreadState.Running;
            nextThread.CpusRunOn |= 1UL << local.Cpu;
            local.Current = nextThread;
            fixed (LogLine* line = &nextThread.Line)
                local.Local->LogLine = (ulong)line;
            fixed (ulong* save = &previous.SavedStackPointer)
                HalContext.Switch(save, nextThread.SavedStackPointer);
        }

        // Nothing runnable here: take a queued thread from the nearest busiest CPU, if its lock is free.
        private static SchedEntity TrySteal(CpuSched local, long now)
        {
            if (Cpus.Count == 1)
                return null;
            FillViews(local.Views, refresh: false);
            var victim = Placement.FindBusiest(local.Cpu, local.Views);
            if (victim < 0)
                return null;
            var from = s_cpus[victim];
            if (!SpinLock.TryAcquire(ref from.Lock, out var state))
                return null;
            var stolen = from.Queue.FindStealable(1UL << local.Cpu);
            if (stolen != null)
                from.Queue.Dequeue(stolen);
            SpinLock.Release(ref from.Lock, state);
            if (stolen == null)
                return null;
            local.Queue.Enqueue(stolen, now);
            return local.Queue.PickNext(now);
        }

        // Periodic balancing from a busy CPU, with no lock held: move one thread between it and the CPU whose load
        // is furthest from its own, if that narrows the gap (equal loads are what make groups fair).
        private static void Balance(int self, long now)
        {
            var views = s_cpus[self].Views;
            FillViews(views, refresh: true);
            var other = Placement.FindImbalance(self, views);
            if (other < 0)
                return;
            var gap = views[other].Load - views[self].Load;
            var from = s_cpus[gap > 0 ? other : self];
            var to = s_cpus[gap > 0 ? self : other];
            var first = from.Cpu < to.Cpu ? from : to;
            var second = from.Cpu < to.Cpu ? to : from;
            SpinLock.AcquireMasked(ref first.Lock);
            SpinLock.AcquireMasked(ref second.Lock);
            var moved = from.Queue.FindStealable(1UL << to.Cpu, gap > 0 ? gap : -gap);
            if (moved != null)
            {
                from.Queue.Dequeue(moved);
                to.Queue.Enqueue(moved, now);
                to.Local->PreemptRequested = 1;
            }

            SpinLock.ReleaseMasked(ref second.Lock);
            SpinLock.ReleaseMasked(ref first.Lock);
            if (moved != null && to.Cpu != self)
                Ipi.Send(to.Cpu, IpiReason.Reschedule);
        }

        // What placement and balancing see. Without `refresh` the other CPUs' numbers are read without their locks
        // (a heuristic may be a little stale); with it, each queue's weights are refreshed under its lock where
        // the lock is free, since a CPU running one thread makes no decisions of its own.
        private static void FillViews(CpuView[] views, bool refresh)
        {
            for (var i = 0; i < views.Length; i++)
            {
                var sched = s_cpus[i];
                var locked = false;
                var state = default(InterruptState);
                if (refresh)
                    locked = SpinLock.TryAcquire(ref sched.Lock, out state);
                if (locked)
                    sched.Queue.RefreshWeights();
                views[i].Online = Cpus.IsOnline(i);
                views[i].Count = sched.Queue.Count;
                views[i].Load = sched.Queue.Load;
                views[i].Idle = sched.Queue.Current == null && sched.Queue.Count == 0;
                views[i].Core = Topology.Core(i);
                views[i].LastLevelCache = Topology.LastLevelCache(i);
                views[i].Node = Topology.Node(i);
                views[i].Class = Topology.Class(i);
                if (locked)
                    SpinLock.Release(ref sched.Lock, state);
            }
        }

        // With the local lock held: arms this CPU's one-shot timer for its next event, or disarms it when there is
        // none (tickless: an idle CPU, or one running a single thread with nothing due, takes no interrupt).
        private static void Reprogram(CpuSched local, long now)
        {
            var next = local.Queue.NextEvent(now);
            if (local.Sleepers != null)
                next = Earlier(next, local.Sleepers.WakeAt);
            if (local.Queue.Count >= 2)
                next = Earlier(next, local.NextBalance > now ? local.NextBalance : now + BalancePeriod);
            next = Earlier(next, Tick.NextDue(local.Cpu));
            if (next == 0)
                HalTimer.Disarm();
            else
                HalTimer.ArmOneShot((ulong)(next > now ? next - now : 1));
        }

        private static long Earlier(long a, long b) => a == 0 || (b != 0 && b < a) ? b : a;

        private static void InsertSleeper(CpuSched local, KernelThread thread)
        {
            if (local.Sleepers == null || thread.WakeAt < local.Sleepers.WakeAt)
            {
                thread.NextSleeper = local.Sleepers;
                local.Sleepers = thread;
                return;
            }

            var before = local.Sleepers;
            while (before.NextSleeper != null && before.NextSleeper.WakeAt <= thread.WakeAt)
                before = before.NextSleeper;
            thread.NextSleeper = before.NextSleeper;
            before.NextSleeper = thread;
        }

        private static void RemoveSleeper(CpuSched local, KernelThread thread)
        {
            if (local.Sleepers == thread)
            {
                local.Sleepers = thread.NextSleeper;
            }
            else
            {
                for (var t = local.Sleepers; t != null; t = t.NextSleeper)
                {
                    if (t.NextSleeper == thread)
                    {
                        t.NextSleeper = thread.NextSleeper;
                        break;
                    }
                }
            }

            thread.NextSleeper = null;
        }

        private static CpuSched LockLocal()
        {
            var local = s_cpus[Cpus.CurrentIndex];
            SpinLock.AcquireMasked(ref local.Lock);
            return local;
        }

        // After a switch the thread may run on another CPU: release that CPU's lock, restore this thread's
        // interrupt state, and free a stack that exited there.
        private static void UnlockAfterSwitch(InterruptState state)
        {
            SpinLock.ReleaseMasked(ref s_cpus[Cpus.CurrentIndex].Lock);
            FinishSwitch();
            HalCpu.RestoreInterrupts(state);
        }

        // Frees the stack of a thread that exited on this CPU, then wakes whoever joins it. Interrupts masked, no
        // lock held: the free waits for a TLB shootdown.
        private static void FinishSwitch()
        {
            var local = s_cpus[Cpus.CurrentIndex];
            SpinLock.AcquireMasked(ref local.Lock);
            var exited = local.Exited;
            local.Exited = null;
            SpinLock.ReleaseMasked(ref local.Lock);
            if (exited == null)
                return;

            KernelStacks.Free(exited.StackBase);
            SpinLock.AcquireMasked(ref s_joinLock);
            exited.StackBase = 0;
            exited.Reaped = true;
            var joiner = exited.Joiner;
            SpinLock.ReleaseMasked(ref s_joinLock);
            if (joiner != null)
                Wake(joiner);
        }

        // Each CPU's idle thread: marks the CPU online, then decides (which may steal) and sleeps until an
        // interrupt when nothing came of it. WaitForInterrupt wakes for one that arrives after the check.
        private static void Idle(nint cpu)
        {
            Cpus.MarkOnline();
            while (true)
            {
                HalCpu.DisableInterrupts();
                HalCpu.CpuLocal->PreemptRequested = 1;
                PreemptIfRequested();
                HalCpu.WaitForInterrupt();
                HalCpu.EnableInterrupts();
            }
        }

        // Where a new thread's first switch lands (each Hal/<Arch>/Context.S trampoline calls it): the switch into
        // it held its CPU's lock with interrupts masked.
        [UnmanagedCallersOnly(EntryPoint = "dk_thread_entry")]
        private static void ThreadEntry()
        {
            SpinLock.ReleaseMasked(ref s_cpus[Cpus.CurrentIndex].Lock);
            FinishSwitch();
            HalCpu.EnableInterrupts();
            var thread = Current;
            thread.Start(thread.Argument);
            if (thread.IsIdle)
                Panic.Now("an idle thread returned");
            Exit();
        }
    }
}
