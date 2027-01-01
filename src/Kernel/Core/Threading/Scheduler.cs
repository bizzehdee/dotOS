using System.Threading;
using System.Runtime.InteropServices;
using DotKernel.Core.Debug;
using DotKernel.Core.Interrupts;
using DotKernel.Core.Mm;
using DotKernel.Core.Power;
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
    /// in CPU-index order or with TryAcquire. A thread may run on an entity it borrowed for a call (#39, Scheduler.Lending.cs);
    /// the scheduler picks entities and runs their <see cref="SchedEntity.Runner"/>.
    /// </remarks>
    internal static unsafe partial class Scheduler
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
            boot.OwnEntity = boot.Entity = new SchedEntity(boot, DefaultGroup);
            var cpu = Cpus.CurrentIndex;
            TakeWork(cpu);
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
            thread.OwnEntity = thread.Entity = new SchedEntity(thread, group ?? DefaultGroup);
            thread.Start = start;
            thread.Argument = argument;
            thread.StackBase = KernelStacks.Allocate();
            thread.SavedStackPointer = HalContext.PrepareStack(thread.StackBase + KernelStacks.StackBytes);
            return thread;
        }

        /// <summary>
        /// A user thread in <paramref name="space"/> (#29) that, once started, enters user mode at
        /// <paramref name="entry"/> with stack pointer <paramref name="stack"/>, <paramref name="argument"/> in the
        /// first argument register and <paramref name="threadPointer"/> in the TLS register.
        /// </summary>
        [KernelAllocates]
        public static KernelThread CreateUser(
            string name, AddressSpace space, ulong entry, ulong stack, ulong argument, ulong threadPointer, SchedGroup group = null)
        {
            var thread = Create(name, &EnterUserMode, 0, group);
            thread.Space = space;
            thread.UserEntry = entry;
            thread.UserStack = stack;
            thread.UserArgument = argument;
            thread.UserThreadPointer = threadPointer;
            return thread;
        }

        /// <summary>
        /// Makes a user thread exit at its next return towards user mode (#29): at once if it is about to enter user
        /// mode, at its next trap or interrupt otherwise. A thread in user mode on another CPU is interrupted.
        /// </summary>
        public static void RequestExit(KernelThread thread)
        {
            Volatile.Write(ref thread.ExitRequested, 1);
            Kick(thread);
        }

        /// <summary>
        /// Interrupts <paramref name="thread"/> if another CPU runs it, so that it reaches its return to user mode, where it
        /// meets what was asked of it (an exit, a suspension, #41).
        /// </summary>
        public static void Kick(KernelThread thread)
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            var self = Cpus.CurrentIndex;
            for (var i = 0; i < Cpus.Count; i++)
            {
                // A racy look is enough: a thread that moves after it still meets the flag on its way out.
                if (i != self && s_cpus[i].Current == thread)
                    Ipi.Send(i, IpiReason.Reschedule);
            }

            HalCpu.RestoreInterrupts(state);
        }

        /// <summary>Ends the calling thread with <paramref name="code"/> (the <c>ThreadExit</c> syscall, #28). Never returns.</summary>
        public static void ExitCurrent(ulong code)
        {
            Current.ExitCode = code;
            Exit();
        }

        /// <summary>
        /// Called by a trap from user mode as it is about to return there: ends the thread if <see cref="RequestExit"/>
        /// asked. Interrupts may be masked; never returns in that case.
        /// </summary>
        public static void ExitIfRequested()
        {
            var thread = Current;
            if (HalCpu.LoadAcquire(ref thread.ExitRequested) != 0)
                Exit();
        }

        /// <summary>Before <see cref="Start"/>: a real-time thread of <paramref name="priority"/> (0–99), limited to <paramref name="budget"/> per <paramref name="period"/>.</summary>
        public static void SetRealTime(KernelThread thread, int priority, long budget, long period)
        {
            thread.OwnEntity.Class = SchedClass.RealTime;
            thread.OwnEntity.Priority = priority < 0 ? 0 : priority > 99 ? 99 : priority;
            thread.OwnEntity.Budget.Configure(budget, period, Now);
        }

        /// <summary>Before <see cref="Start"/>: runs only when its CPU has nothing else to do.</summary>
        public static void SetIdleClass(KernelThread thread) => thread.OwnEntity.Class = SchedClass.Idle;

        /// <summary>
        /// One bit per CPU it may run on. Before <see cref="Start"/>, or at any time: a thread queued on a CPU the mask
        /// leaves out moves at once, and one running there moves at its next switch, which this forces (#29). The mask is the
        /// thread's: the entity it runs on, its own or a borrowed one, carries a copy (#39).
        /// </summary>
        public static void SetAffinity(KernelThread thread, ulong mask)
        {
            thread.Affinity = mask;
            var state = HalCpu.SaveAndDisableInterrupts();
            while (true)
            {
                var entity = thread.Entity;
                if (entity == null)
                    break;      // lent out: the mask goes onto the entity that comes back (#39)
                var cpu = entity.Cpu;
                if (cpu < 0 || !entity.IsQueued)
                {
                    // Not on any queue yet (or blocked): placement reads the mask when it is next placed.
                    entity.Affinity = mask;
                    break;
                }

                var sched = s_cpus[cpu];
                SpinLock.AcquireMasked(ref sched.Lock);
                if (entity.Cpu != cpu || thread.Entity != entity)
                {
                    SpinLock.ReleaseMasked(ref sched.Lock);
                    continue;
                }

                entity.Affinity = mask;
                var allowed = MayRun(mask, cpu);
                var move = !allowed && entity.IsQueued && sched.Current != thread;
                if (move)
                {
                    sched.Queue.Account(Now);
                    sched.Queue.Dequeue(entity);
                }
                else if (!allowed && sched.Current == thread)
                {
                    sched.Local->PreemptRequested = 1;
                }

                SpinLock.ReleaseMasked(ref sched.Lock);
                if (move)
                    Place(thread);
                else if (!allowed && sched.Current == thread && cpu != Cpus.CurrentIndex)
                    Ipi.Send(cpu, IpiReason.Reschedule);
                else if (!allowed && sched.Current == thread)
                    PreemptIfRequested();
                break;
            }

            HalCpu.RestoreInterrupts(state);
        }

        /// <summary>Before <see cref="Start"/>: its EEVDF request length, 0.1 to 100 ms; shorter means lower latency.</summary>
        public static void SetSlice(KernelThread thread, long nanoseconds) =>
            thread.OwnEntity.SliceNanoseconds = nanoseconds < FairQueue.MinimumSliceNanoseconds ? FairQueue.MinimumSliceNanoseconds
                : nanoseconds > FairQueue.MaximumSliceNanoseconds ? FairQueue.MaximumSliceNanoseconds : nanoseconds;

        /// <summary>
        /// Makes the thread runnable. It holds a reference on itself until its stack is freed (#115), and counts as one of its
        /// process's live threads.
        /// </summary>
        public static void Start(KernelThread thread) => TryStart(thread);

        /// <summary>As <see cref="Start"/>; false, starting nothing, when its process has ended or it was started before.</summary>
        public static bool TryStart(KernelThread thread)
        {
            if (Interlocked.Exchange(ref thread.StartedFlag, 1) != 0)
                return false;
            if (thread.Process != null && !thread.Process.TryThreadStarted())
                return false;       // never startable now: its process has ended

            thread.AddReference();
            thread.State = ThreadState.Ready;
            Place(thread);
            return true;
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

        /// <summary>
        /// Waits until <see cref="Wake"/> or until the clock reads <paramref name="time"/> (#41: a futex's timeout); returns at
        /// once if a wake already came or the time has passed.
        /// </summary>
        public static void BlockUntil(long time)
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            var local = LockLocal();
            var now = Now;
            var current = local.Current;
            if (current.WakePending || time <= now || current.IsIdle)
            {
                current.WakePending = false;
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
        public static void Wake(KernelThread thread) => Wake(thread, switchHere: true);

        /// <summary>
        /// As <see cref="Wake"/>, but a thread placed on this CPU only asks for a switch here, taken at the caller's next
        /// preemption point: for code that runs after a switch (FinishSwitch) or in a trap handler.
        /// </summary>
        public static void WakeWithoutSwitch(KernelThread thread) => Wake(thread, switchHere: false);

        /// <summary>
        /// Wakes a thread whose wait the caller ended, and drops the reference the caller took on it before that (#145). Once its
        /// wait is over any other wake (the reaper's, when its process is killed) lets it run, exit and be freed before this one
        /// reaches it, so whoever ends a wait must hold the thread. The reaper drops a last reference: freeing a thread can end
        /// its process, which must not happen here.
        /// </summary>
        public static void WakeAndRelease(KernelThread thread, bool switchHere = true)
        {
            Wake(thread, switchHere);
            ReleaseAnywhere(thread);
        }

        /// <summary>Drops a reference on <paramref name="thread"/>, through the reaper when it is the last.</summary>
        public static void ReleaseAnywhere(KernelThread thread)
        {
            // Its own reference has gone when this is the last, so the reaper's list, which that one used, is free to hold it.
            if (!thread.TryReleaseShared())
                ProcessReaper.ReleaseLater(thread);
        }

        // As Wake; without `switchHere`, a thread placed on this CPU only asks for a switch here (see Place).
        private static void Wake(KernelThread thread, bool switchHere)
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            CpuSched sched;
            while (true)
            {
                // A thread whose entity is lent out (#39) waits only for its reply, which brings the entity back and makes it
                // runnable without a wake; every wait loops on its own condition, so a stray wake has nothing to do.
                var entity = thread.Entity;
                if (entity == null)
                {
                    HalCpu.RestoreInterrupts(state);
                    return;
                }

                var cpu = entity.Cpu < 0 ? Cpus.CurrentIndex : entity.Cpu;
                sched = s_cpus[cpu];
                SpinLock.AcquireMasked(ref sched.Lock);
                if (thread.Entity == entity && (entity.Cpu < 0 || entity.Cpu == cpu))
                    break;
                SpinLock.ReleaseMasked(ref sched.Lock);
            }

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
                Place(thread, switchHere);
            HalCpu.RestoreInterrupts(state);
        }

        /// <summary>
        /// Waits until <paramref name="thread"/> has exited and its stack is freed, then gives up the creator's reference,
        /// which frees it once no capability names it (#33), and returns its exit code (#28; 0 for a kernel thread).
        /// </summary>
        public static ulong Join(KernelThread thread)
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

            var code = thread.ExitCode;
            thread.Release();       // Join's reference: frees it unless a capability still names it (#33)
            return code;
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
                if (MayRun(sleeper.Entity.Affinity, local.Cpu) && (elsewhereCount == elsewhere.Length || IsNearHome(sleeper.Entity, local.Cpu)))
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

        // On its home node, or without one (#103). A sleeper that is due elsewhere is placed anew, or it would never get back.
        private static bool IsNearHome(SchedEntity entity, int cpu) =>
            entity.Group.HomeNode < 0 || entity.Group.HomeNode == Topology.Node(cpu);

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
        // again. Interrupts may be on; no lock is held. On this CPU, in thread context, it switches now if it should, unless
        // `switchHere` is false: then the switch waits for the caller's own preemption point (FinishSwitch's callers, #39).
        private static void Place(KernelThread thread, bool switchHere = true)
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            var self = Cpus.CurrentIndex;
            var views = s_cpus[self].Views;
            FillViews(views, refresh: false);
            int target;
            CpuSched sched;
            while (true)
            {
                target = Placement.Choose(thread.Entity, thread.Entity.Cpu, views);
                var last = thread.Entity.Cpu;
                if (last >= 0 && last != target)
                {
                    // Under the lock of the CPU it leaves, so that a wake that holds that lock finishes with the thread first (#157).
                    SpinLock.AcquireMasked(ref s_cpus[last].Lock);
                    thread.Entity.Cpu = target;
                    SpinLock.ReleaseMasked(ref s_cpus[last].Lock);
                }

                sched = s_cpus[target];
                SpinLock.AcquireMasked(ref sched.Lock);
                if (!sched.IsGone)
                    break;
                // It went after it was chosen (#101).
                SpinLock.ReleaseMasked(ref sched.Lock);
                FillViews(views, refresh: false);
            }

            var now = Now;
            sched.Queue.Account(now);
            sched.Queue.Enqueue(thread.Entity, now);
            sched.Queue.ShouldPreempt(thread.Entity);
            sched.Local->PreemptRequested = 1;
            SpinLock.ReleaseMasked(ref sched.Lock);
            if (target != self)
                Ipi.Send(target, IpiReason.Reschedule);
            else if (switchHere && sched.Local->InterruptDepth == 0)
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
            EndCallOnExit(local, current);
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
            var displaced = entity != null && entity.IsQueued && previous.State == ThreadState.Running
                && !MayRun(entity.Affinity, local.Cpu);
            if (entity != null && entity.IsQueued && (previous.State != ThreadState.Running || displaced))
                local.Queue.Dequeue(entity);
            if (previous.State == ThreadState.Blocked && previous.LendTo != null)
                ParkLoan(local, previous);

            local.Queue.RefreshWeights();
            var next = IsWorking(local.Cpu) ? local.Queue.PickNext(now) ?? TrySteal(local, now) : null;
            local.Queue.SetCurrent(next, now);
            Reprogram(local, now);
            var nextThread = next != null ? (KernelThread)next.Runner : local.Idle;
            if (nextThread == previous)
                return;

            if (previous.State == ThreadState.Running)
                previous.State = ThreadState.Ready;
            if (displaced)
                local.Displaced = previous;
            SwitchTo(local, previous, nextThread);
        }

        // With the local lock held: makes `next` this CPU's running thread and switches to it. Returns, possibly on another
        // CPU, with that CPU's lock held.
        private static void SwitchTo(CpuSched local, KernelThread previous, KernelThread next)
        {
            next.State = ThreadState.Running;
            next.CpusRunOn |= 1UL << local.Cpu;
            local.Current = next;
            fixed (LogLine* line = &next.Line)
                local.Local->LogLine = (ulong)line;
            SwitchUserState(local, previous, next);
            fixed (ulong* save = &previous.SavedStackPointer)
                HalContext.Switch(save, next.SavedStackPointer);
        }

        // Before a switch (#29): keeps the outgoing user thread's TLS register, makes the next thread's address space
        // the CPU's (or the kernel's alone, so a destroyed space is never left active), and, for a user thread, loads
        // its TLS register and points traps from user mode at its kernel stack.
        private static void SwitchUserState(CpuSched local, KernelThread previous, KernelThread next)
        {
            if (previous.IsUser)
                previous.UserThreadPointer = HalContext.SaveUserThreadPointer(previous.UserThreadPointer);

            var space = next.Space;
            if (space != local.ActiveSpace)
            {
                if (space == null)
                    HalMmu.ActivateKernelOnly();
                else
                    HalMmu.ActivateUser(space.Root, space.Asid, space.Asid == AsidPool.Shared);
                local.ActiveSpace = space;
            }

            if (space != null)
            {
                // Another program than the last one here, whatever ran in between (#113).
                if (space.Owner != local.LastProgram)
                {
                    HalCpu.SeparatePrograms();
                    local.LastProgram = space.Owner;
                }

                HalCpu.SetProgramKey(space.ReturnKeyLow, space.ReturnKeyHigh);

                // Its process's I/O ports (#54, x86): the TSS's bitmap, or none, so every port faults.
                var process = next.Process;
                if (process != null)
                    HalCpu.SetIoPermissions(process.IoBitmap, process.IoBitmapKey);
                HalContext.RestoreUserThreadPointer(next.UserThreadPointer);
                HalContext.SetKernelStackTop(local.Local, next.StackBase + KernelStacks.StackBytes);
            }
        }

        // Where a user thread's first switch lands (through dk_thread_entry): into user mode, never to return. An
        // exit requested before it ever ran ends it here.
        private static void EnterUserMode(nint unused)
        {
            var thread = Current;
            ThreadControl.StopIfSuspended();        // suspended before it ever ran (#41)
            if (HalCpu.LoadAcquire(ref thread.ExitRequested) != 0)
                return;
            HalCpu.DisableInterrupts();
            HalContext.EnterUser(thread.StackBase + KernelStacks.StackBytes, thread.UserEntry, thread.UserStack, thread.UserArgument, thread.UserThreadPointer);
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
            var stolen = from.Queue.FindStealable(1UL << local.Cpu, 0, Topology.Node(victim), Topology.Node(local.Cpu));
            if (stolen != null)
            {
                from.Queue.Dequeue(stolen);
                stolen.Cpu = local.Cpu;         // while both locks are held (#157)
            }

            SpinLock.Release(ref from.Lock, state);
            if (stolen == null)
                return null;
            local.Queue.Enqueue(stolen, now);
            return local.Queue.PickNext(now);
        }

        // Periodic balancing from a busy CPU, with no lock held: move one thread between it and the CPU whose load
        // is furthest from its own, if that narrows the gap (equal loads are what make groups fair), or else one that takes its turn
        // at a CPU with less to do (#232).
        private static void Balance(int self, long now)
        {
            var views = s_cpus[self].Views;
            FillViews(views, refresh: true);
            var other = Placement.FindImbalance(self, views);
            if (other >= 0)
            {
                var isPull = views[other].Load > views[self].Load;
                if (MoveOne(isPull ? other : self, isPull ? self : other, isTurn: false, now))
                    return;
            }

            var lighter = Placement.FindTurn(self, now, views);
            if (lighter >= 0)
                MoveOne(self, lighter, isTurn: true, now);
        }

        private static bool MoveOne(int fromCpu, int toCpu, bool isTurn, long now)
        {
            var from = s_cpus[fromCpu];
            var to = s_cpus[toCpu];
            var first = fromCpu < toCpu ? from : to;
            var second = fromCpu < toCpu ? to : from;
            SpinLock.AcquireMasked(ref first.Lock);
            SpinLock.AcquireMasked(ref second.Lock);
            SchedEntity moved = null;
            var gap = from.Queue.Load - to.Queue.Load;
            // It may have changed since the CPUs were looked at.
            if (!to.IsGone && gap > 0)
                moved = isTurn ? from.Queue.FindForTurn(1UL << toCpu, gap) : from.Queue.FindStealable(1UL << toCpu, gap, Topology.Node(fromCpu), Topology.Node(toCpu));
            if (moved != null)
            {
                from.Queue.MoveTo(to.Queue, moved, now);
                to.Local->PreemptRequested = 1;
                if (isTurn)
                    moved.TurnAt = from.Queue.TurnAt = to.Queue.TurnAt = now;
            }

            SpinLock.ReleaseMasked(ref second.Lock);
            SpinLock.ReleaseMasked(ref first.Lock);
            if (moved != null && toCpu != Cpus.CurrentIndex)
                Ipi.Send(toCpu, IpiReason.Reschedule);
            return moved != null;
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
                views[i].Online = IsWorking(i);
                views[i].Count = sched.Queue.Count;
                views[i].Load = sched.Queue.Load;
                views[i].TurnAt = sched.Queue.TurnAt;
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
            local.TimerDue = next;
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

        // After a switch the thread may run on another CPU: release that CPU's lock, finish what the switch left, and
        // restore this thread's interrupt state.
        private static void UnlockAfterSwitch(InterruptState state)
        {
            SpinLock.ReleaseMasked(ref s_cpus[Cpus.CurrentIndex].Lock);
            FinishSwitchAndPreempt();
            HalCpu.RestoreInterrupts(state);
        }

        // Interrupts masked, no lock held: FinishSwitch, then any switch its work asked for here, in a loop at this depth.
        // Switching from inside FinishSwitch instead would leave its frames on the stack of a thread that is switched out
        // again as it resumes, one more chain each time, until the stack overflows (#39: a deferred loan is published there
        // on every call).
        private static void FinishSwitchAndPreempt()
        {
            FinishSwitch();
            while (HalCpu.CpuLocal->PreemptRequested != 0 && HalCpu.CpuLocal->InterruptDepth == 0)
            {
                var local = LockLocal();
                local.Local->PreemptRequested = 0;
                var now = Now;
                local.Queue.Account(now);
                Schedule(local, now);
                SpinLock.ReleaseMasked(ref s_cpus[Cpus.CurrentIndex].Lock);
                FinishSwitch();
            }
        }

        // Places a thread displaced from this CPU by its affinity, or handed an entity here that it may not run on, or given its
        // entity back by an exiting server (#39, #40); wakes a caller whose call an exit ended; publishes an entity a thread
        // blocked here to lend (#39); and frees the stack of a thread that exited on this CPU, then wakes
        // whoever joins it. Interrupts masked, no lock held: the free waits for a TLB shootdown.
        private static void FinishSwitch()
        {
            var local = s_cpus[Cpus.CurrentIndex];
            SpinLock.AcquireMasked(ref local.Lock);
            var exited = local.Exited;
            local.Exited = null;
            var displaced = local.Displaced;
            local.Displaced = null;
            var handedOver = local.HandedOver;
            local.HandedOver = null;
            var abandoned = local.Abandoned;
            local.Abandoned = null;
            var loan = local.LoanEntity;
            var loanFrom = local.LoanFrom;
            var loanTo = local.LoanTo;
            local.LoanEntity = null;
            local.LoanFrom = null;
            local.LoanTo = null;
            SpinLock.ReleaseMasked(ref local.Lock);

            // Their switch out is complete, so another CPU may now take them.
            if (displaced != null)
                Place(displaced, switchHere: false);
            if (handedOver != null)
                Place(handedOver, switchHere: false);
            if (abandoned != null)
                WakeAndRelease(abandoned, switchHere: false);
            if (loanTo != null)
                PublishLoan(loan, loanFrom, loanTo);
            if (exited == null)
                return;

            KernelStacks.Free(exited.StackBase);
            exited.StackBase = 0;

            // Its CPU has switched away from its address space by now, so its process may be reclaimed (#115). The reference
            // a started thread holds on itself goes too: a kernel thread's now, before a joiner can see it reaped, since its
            // creator joins it or keeps it; a process's thread's through the reaper, after, because its release can be its
            // process's last and closing a process's capabilities must not happen here.
            var process = exited.Process;
            process?.ThreadEnded(exited);
            var started = exited.StartedFlag != 0;
            if (started && process == null)
                exited.Release();

            SpinLock.AcquireMasked(ref s_joinLock);
            exited.Reaped = true;
            var joiner = exited.Joiner;
            SpinLock.ReleaseMasked(ref s_joinLock);
            if (started && process != null)
                ProcessReaper.ReleaseLater(exited);
            if (joiner != null)
                Wake(joiner, switchHere: false);
        }

        // Each CPU's idle thread: marks the CPU online, then decides (which may steal) and sleeps until an
        // interrupt when nothing came of it. WaitForInterrupt wakes for one that arrives after the check. When the CPU is to go (#101), it gives its work
        // away and does not come back from LeaveHere.
        private static void Idle(nint cpu)
        {
            Cpus.MarkOnline();
            TakeWork((int)cpu);
            while (true)
            {
                HalCpu.DisableInterrupts();
                HalCpu.CpuLocal->PreemptRequested = 1;
                PreemptIfRequested();
                if (!IsWorking((int)cpu))
                {
                    if (TryGiveAwayWork((int)cpu))
                        Cpus.LeaveHere();
                    HalCpu.EnableInterrupts();
                    continue;
                }

                var due = s_cpus[cpu].TimerDue;
                CpuPower.Wait(due == 0 ? long.MaxValue : due - (long)Clock.Nanoseconds);
                HalCpu.EnableInterrupts();
            }
        }

        // Where a new thread's first switch lands (each Hal/<Arch>/Context.S trampoline calls it): the switch into
        // it held its CPU's lock with interrupts masked.
        [UnmanagedCallersOnly(EntryPoint = "dk_thread_entry")]
        private static void ThreadEntry()
        {
            SpinLock.ReleaseMasked(ref s_cpus[Cpus.CurrentIndex].Lock);
            FinishSwitchAndPreempt();
            HalCpu.EnableInterrupts();
            var thread = Current;
            thread.Start(thread.Argument);
            if (thread.IsIdle)
                Panic.Now("an idle thread returned");
            Exit();
        }
    }
}
