using System.Threading;
using DotKernel.Core.Sched;
using DotKernel.Core.Smp;
using DotKernel.Core.Sync;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Threading
{
    /// <summary>
    /// Scheduling-context lending (#39, plan §2 "IPC-aware accounting"): a server runs a <c>Call</c> on its caller's entity, so
    /// the call's time is charged to the caller's weight, budget and process group, and the entity goes back with the reply.
    /// A server that calls on passes the entity on; each hop records its <see cref="KernelThread.Lender"/>.
    /// </summary>
    /// <remarks>
    /// An entity reaches its borrower in one of four ways, each counted:
    /// <list type="bullet">
    /// <item><b>Direct:</b> the partner has switched out and may run here, so this CPU switches straight to it and the entity
    /// stays this CPU's running one.</item>
    /// <item><b>Placed:</b> the same, but the partner's affinity keeps it off this CPU, so it is placed on the entity.</item>
    /// <item><b>Deferred:</b> the receiver hasn't switched out yet, so the caller parks its entity as it blocks, and the next
    /// thread on its CPU publishes it, once the caller's switch out is complete.</item>
    /// <item><b>Taken:</b> a receiver takes the entity of a caller that queued and switched out before it.</item>
    /// </list>
    /// A borrower's lender has always finished switching out, so taking the lender without its CPU's lock (to switch to it or
    /// place it on the returned entity) never finds its stack in use. A thread's <see cref="KernelThread.Entity"/> names, in
    /// <see cref="SchedEntity.Cpu"/>, the CPU it last ran on; an entity given back to a switched-out lender names the CPU it came
    /// back on, which is as good for <see cref="Wake"/>, since that thread is not running anywhere.
    /// </remarks>
    internal static unsafe partial class Scheduler
    {
        private static long s_directHandOvers;
        private static long s_placedHandOvers;
        private static long s_deferredHandOvers;
        private static long s_takenHandOvers;
        private static long s_recalls;

        /// <summary>How <see cref="TakeLoan"/> ended.</summary>
        public enum Loan
        {
            /// <summary>The receiver runs on the caller's entity now.</summary>
            Taken,

            /// <summary>The caller lends it as it blocks; the receiver waits for it.</summary>
            Deferred,

            /// <summary>The caller was killed meanwhile (#40): nothing is lent, and the receiver's reply will be dropped.</summary>
            Abandoned,
        }

        public static long DirectHandOvers => HalCpu.LoadAcquire(ref s_directHandOvers);

        public static long PlacedHandOvers => HalCpu.LoadAcquire(ref s_placedHandOvers);

        public static long DeferredHandOvers => HalCpu.LoadAcquire(ref s_deferredHandOvers);

        public static long TakenHandOvers => HalCpu.LoadAcquire(ref s_takenHandOvers);

        /// <summary>Entities recalled from servers because their caller was killed (#40).</summary>
        public static long Recalls => HalCpu.LoadAcquire(ref s_recalls);

        /// <summary>For the <c>ipc-pingpong-deferred</c> scenario only: <see cref="TryClaim"/> always fails, so every call is deferred.</summary>
        public static bool ForceDeferredHandOver { get; set; }

        /// <summary>
        /// For the <c>user-kill-lend</c> scenario only: how long <see cref="Borrow"/> stops between taking an entity and queueing
        /// it, so that a kill meets it there (#157).
        /// </summary>
        public static long BorrowPause { get; set; }

        /// <summary>
        /// For the <c>user-kill-chain</c> scenario only: how long a server stops between answering its caller and giving back the entity it
        /// borrowed, so that a kill further up the chain meets it there (#170).
        /// </summary>
        public static long ReplyPause { get; set; }

        /// <summary>See <see cref="ReplyPause"/>.</summary>
        public static void PauseAfterReply()
        {
            for (var until = Now + ReplyPause; Now < until;)
                HalCpu.SpinWaitHint();
        }

        /// <summary>
        /// For a caller that has just delivered a Call to <paramref name="receiver"/>, which it took off an endpoint's queue (so
        /// nothing else will wake it): whether the receiver has switched out, in which case it is now the caller's to run
        /// (<see cref="HandOver"/>). Otherwise the receiver is still on its way to block, and the call is deferred.
        /// </summary>
        public static bool TryClaim(KernelThread receiver)
        {
            if (ForceDeferredHandOver)
                return false;

            var state = HalCpu.SaveAndDisableInterrupts();
            var claimed = false;
            while (true)
            {
                // A receiver has run, so its entity (its own: a thread returns any loan before it waits to receive) names a CPU.
                var entity = receiver.Entity;
                var cpu = entity.Cpu;
                var sched = s_cpus[cpu];
                SpinLock.AcquireMasked(ref sched.Lock);
                if (receiver.Entity != entity || entity.Cpu != cpu)
                {
                    SpinLock.ReleaseMasked(ref sched.Lock);
                    continue;
                }

                if (receiver.State == ThreadState.Blocked && sched.Current != receiver)
                {
                    // On no queue: only the claimer makes it run, on the entity it brings. Its own is out of reach until then,
                    // since a wake that found it would hold the lock of a CPU the receiver no longer runs on (#157).
                    receiver.State = ThreadState.Ready;
                    receiver.Entity = null;
                    claimed = true;
                }

                SpinLock.ReleaseMasked(ref sched.Lock);
                break;
            }

            HalCpu.RestoreInterrupts(state);
            return claimed;
        }

        /// <summary>
        /// The calling thread blocks for its reply and lends its entity to <paramref name="receiver"/>, which it claimed: straight
        /// to it on this CPU when its affinity allows, through placement otherwise. Returns once the caller runs again.
        /// </summary>
        public static void HandOver(KernelThread receiver)
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            var local = LockLocal();
            var now = Now;
            local.Queue.Account(now);
            var caller = local.Current;
            var entity = caller.Entity;
            caller.State = ThreadState.Blocked;
            caller.Entity = null;
            entity.Runner = receiver;
            entity.Affinity = receiver.Affinity;
            receiver.Entity = entity;
            receiver.Lender = caller;
            if ((receiver.Affinity & (1UL << local.Cpu)) != 0)
            {
                // The entity stays this CPU's running one, so its slice and accounting simply go on, in the caller's time.
                Interlocked.Add(ref s_directHandOvers, 1);
                SwitchTo(local, caller, receiver);
            }
            else
            {
                Interlocked.Add(ref s_placedHandOvers, 1);
                local.Queue.Dequeue(entity);
                local.HandedOver = receiver;
                Schedule(local, now);
            }

            UnlockAfterSwitch(state);
        }

        /// <summary>
        /// For a thread that received a Call from <paramref name="caller"/>: takes the caller's entity now if the caller has
        /// switched out (<see cref="Loan.Taken"/>); otherwise the caller lends it as it blocks (<see cref="KernelThread.LendTo"/>),
        /// and the receiver must wait for it and then <see cref="AdoptLoan"/> (<see cref="Loan.Deferred"/>). A caller completed by
        /// a kill since the receive (#40) lends nothing (<see cref="Loan.Abandoned"/>); it may have exited since, so the receiver
        /// holds a reference on it (#145).
        /// </summary>
        public static Loan TakeLoan(KernelThread self, KernelThread caller)
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            SchedEntity taken = null;
            var abandoned = false;
            while (true)
            {
                // A queued caller has run and has lent nothing yet, so it has an entity naming a CPU.
                var entity = caller.Entity;
                var cpu = entity.Cpu;
                var sched = s_cpus[cpu];
                SpinLock.AcquireMasked(ref sched.Lock);
                if (caller.Entity != entity || entity.Cpu != cpu)
                {
                    SpinLock.ReleaseMasked(ref sched.Lock);
                    continue;
                }

                // The pair holds unless Abandon completed the caller, which it does only under this same lock.
                SpinLock.AcquireMasked(ref Ipc.IpcCalls.ReplyLock);
                abandoned = self.ReplyTo != caller;
                SpinLock.ReleaseMasked(ref Ipc.IpcCalls.ReplyLock);
                if (abandoned)
                {
                }
                else if (caller.State == ThreadState.Blocked && sched.Current != caller)
                {
                    caller.Entity = null;
                    taken = entity;
                }
                else
                {
                    caller.LendTo = self;
                }

                SpinLock.ReleaseMasked(ref sched.Lock);
                break;
            }

            if (taken != null)
            {
                Interlocked.Add(ref s_takenHandOvers, 1);
                Borrow(self, taken, caller);
            }

            HalCpu.RestoreInterrupts(state);
            return abandoned ? Loan.Abandoned : taken != null ? Loan.Taken : Loan.Deferred;
        }

        /// <summary>Runs the calling thread on the entity published to it (<see cref="KernelThread.LoanReady"/>).</summary>
        public static void AdoptLoan(KernelThread self)
        {
            Volatile.Write(ref self.LoanReady, 0);
            var loan = self.LoanPending;
            var lender = self.LoanFrom;
            self.LoanPending = null;
            self.LoanFrom = null;
            Borrow(self, loan, lender);
        }

        /// <summary>
        /// Gives the entity the calling thread borrowed back to its lender, and runs the thread on its own again. With
        /// <paramref name="lenderRunnable"/> (its reply has been delivered) the lender runs on it: straight away on this CPU when
        /// <paramref name="block"/> says this thread is about to wait, no wake is pending and the lender may run here; placed
        /// otherwise. Without it, the lender stays blocked holding its entity.
        /// </summary>
        public static void ReturnLoan(KernelThread self, bool lenderRunnable, bool block)
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            var local = LockLocal();
            var lender = self.Lender;
            if (lender == null)
            {
                // Recalled since the caller looked (#40): it runs on its own entity already.
                SpinLock.ReleaseMasked(ref local.Lock);
                HalCpu.RestoreInterrupts(state);
                return;
            }

            var now = Now;
            local.Queue.Account(now);
            var entity = self.Entity;
            var own = self.OwnEntity;
            self.Lender = null;
            entity.Runner = lender;
            entity.Affinity = lender.Affinity;
            lender.Entity = entity;
            own.Cpu = local.Cpu;
            Interlocked.MemoryBarrier();        // its CPU before the entity is found through the thread (#157), here and below
            self.Entity = own;

            if (block && lenderRunnable && !self.WakePending && (lender.Affinity & (1UL << local.Cpu)) != 0)
            {
                // The entity stays this CPU's running one; this thread waits on its own, which is on no queue.
                Interlocked.Add(ref s_directHandOvers, 1);
                self.State = ThreadState.Blocked;
                SwitchTo(local, self, lender);
                UnlockAfterSwitch(state);
                return;
            }

            local.Queue.Dequeue(entity);
            local.Queue.Enqueue(own, now);
            local.Queue.SetCurrent(own, now);
            if (lenderRunnable)
                lender.State = ThreadState.Ready;
            SpinLock.ReleaseMasked(ref local.Lock);
            if (lenderRunnable)
            {
                Interlocked.Add(ref s_placedHandOvers, 1);
                Place(lender);
            }

            HalCpu.RestoreInterrupts(state);
        }

        // Runs `self`, which runs on its own entity, on `entity` from now on, as a call from `lender`. The entity may come from
        // another CPU and is on no queue.
        private static void Borrow(KernelThread self, SchedEntity entity, KernelThread lender)
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            var local = LockLocal();
            var now = Now;
            local.Queue.Account(now);
            var own = self.Entity;
            if (own.IsQueued)
                local.Queue.Dequeue(own);

            // Before anyone can find it through this thread (Recall, Wake), so that they take this CPU's lock (#157).
            entity.Cpu = local.Cpu;
            Interlocked.MemoryBarrier();
            entity.Runner = self;
            entity.Affinity = self.Affinity;
            self.Entity = entity;
            self.Lender = lender;
            for (var until = Now + BorrowPause; Now < until;)
                HalCpu.SpinWaitHint();
            local.Queue.Enqueue(entity, now);
            local.Queue.SetCurrent(entity, now);

            // The lent entity need not be the one to run here now.
            local.Local->PreemptRequested = 1;
            SpinLock.ReleaseMasked(ref local.Lock);
            PreemptIfRequested();
            HalCpu.RestoreInterrupts(state);
        }

        // From Schedule, lock held: `lender` blocked to lend its entity (already off the queue) to its LendTo. The next thread on
        // this CPU publishes it, after this switch out is complete.
        private static void ParkLoan(CpuSched local, KernelThread lender)
        {
            local.LoanEntity = lender.Entity;
            local.LoanFrom = lender;
            local.LoanTo = lender.LendTo;
            lender.LendTo = null;
            lender.Entity = null;
        }

        // From FinishSwitch, no lock held.
        private static void PublishLoan(SchedEntity loan, KernelThread lender, KernelThread borrower)
        {
            borrower.AddReference();            // it may run, exit and be freed as soon as the loan is ready
            borrower.LoanPending = loan;
            borrower.LoanFrom = lender;
            Volatile.Write(ref borrower.LoanReady, 1);
            Interlocked.Add(ref s_deferredHandOvers, 1);
            WakeAndRelease(borrower, switchHere: false);
        }

        // From Exit, lock held: an exiting thread ends the call it holds (#40). Its caller completes with PeerDied; an entity
        // the thread borrowed goes back to its lender, which the next thread on this CPU places (HandedOver), and a caller
        // holding its own entity is woken there (Abandoned, with a reference).
        private static void EndCallOnExit(CpuSched local, KernelThread current)
        {
            var lender = current.Lender;
            if (lender != null)
            {
                var entity = current.Entity;
                if (entity.IsQueued)
                    local.Queue.Dequeue(entity);
                entity.Runner = lender;
                entity.Affinity = lender.Affinity;
                lender.Entity = entity;
                current.Lender = null;
                current.OwnEntity.Cpu = local.Cpu;
                Interlocked.MemoryBarrier();
                current.Entity = current.OwnEntity;
            }

            SpinLock.AcquireMasked(ref Ipc.IpcCalls.ReplyLock);
            var caller = current.ReplyTo;
            current.ReplyTo = null;
            current.ReplyAbandoned = false;
            var completed = false;
            if (caller != null)
            {
                caller.ReplyFrom = null;
                completed = caller.IpcWaiting == (int)Ipc.IpcWait.AwaitingReply;
                if (completed)
                {
                    if (caller != lender)
                        caller.AddReference();
                    caller.IpcStatus = DotOS.Abi.Status.PeerDied;
                    Volatile.Write(ref caller.IpcWaiting, (int)Ipc.IpcWait.None);
                }
            }

            var lenderRunnable = lender != null && lender.IpcWaiting == (int)Ipc.IpcWait.None;
            SpinLock.ReleaseMasked(ref Ipc.IpcCalls.ReplyLock);

            // An exit never comes between a reply and its loan's return, so the lender is the caller whose call just ended.
            if (lenderRunnable)
            {
                lender.State = ThreadState.Ready;
                local.HandedOver = lender;
            }

            if (completed && caller != lender)
                local.Abandoned = caller;
        }

        /// <summary>
        /// From the process reaper, for a thread of a killed process that waits for a reply (#40): ends its call with
        /// <see cref="DotOS.Abi.Status.PeerDied"/> so that it can run and exit. Its entity, if lent, is recalled from whichever server
        /// holds it, and every server between them runs on its own; the server that would have answered finds its reply dropped.
        /// False when nothing could be done yet (the entity is between two threads, or the caller is still on its way to
        /// block): the reaper tries again.
        /// </summary>
        public static bool Abandon(KernelThread caller)
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            var done = caller.Entity != null ? CompleteUnlent(caller) : Recall(caller);
            HalCpu.RestoreInterrupts(state);
            return done;
        }

        // A caller holding its own entity, blocked for a reply: its server waits to receive or handles a Send meanwhile.
        private static bool CompleteUnlent(KernelThread caller)
        {
            CpuSched sched;
            SchedEntity entity;
            while (true)
            {
                entity = caller.Entity;
                if (entity == null)
                    return false;       // lent since: next time
                var cpu = entity.Cpu;
                sched = s_cpus[cpu < 0 ? Cpus.CurrentIndex : cpu];
                SpinLock.AcquireMasked(ref sched.Lock);
                if (caller.Entity == entity && entity.Cpu == cpu)
                    break;
                SpinLock.ReleaseMasked(ref sched.Lock);
            }

            // Still running, or about to lend its entity as it blocks: next time.
            var completed = false;
            if (caller.State == ThreadState.Blocked && sched.Current != caller && caller.LendTo == null)
            {
                SpinLock.AcquireMasked(ref Ipc.IpcCalls.ReplyLock);
                if (caller.IpcWaiting == (int)Ipc.IpcWait.AwaitingReply)
                {
                    DropReply(caller);
                    completed = true;
                }

                SpinLock.ReleaseMasked(ref Ipc.IpcCalls.ReplyLock);
            }

            SpinLock.ReleaseMasked(ref sched.Lock);
            if (completed)
                Wake(caller, switchHere: false);        // interrupts masked: the reaper switches at its next wait
            return completed;
        }

        // Under the reply lock: the caller's call ends with PeerDied, and its server's reply is dropped.
        private static void DropReply(KernelThread caller)
        {
            var server = caller.ReplyFrom;
            if (server != null && server.ReplyTo == caller)
            {
                server.ReplyTo = null;
                server.ReplyAbandoned = true;
            }

            caller.ReplyFrom = null;
            caller.IpcStatus = DotOS.Abi.Status.PeerDied;
            Volatile.Write(ref caller.IpcWaiting, (int)Ipc.IpcWait.None);
        }

        // A caller that lent its entity. Every change to a lending chain is made under the lock of the CPU its entity is on, so
        // the chain is read and changed under that lock alone.
        private static bool Recall(KernelThread caller)
        {
            // The entity the caller lent is its chain's root's own: the caller may itself run on one lent to it.
            var root = caller;
            while (root.Lender != null)
                root = root.Lender;
            var entity = root.OwnEntity;
            var holder = (KernelThread)entity.Runner;
            Interlocked.MemoryBarrier();        // the holder's CPU, not one from before it held the entity (#157: Borrow)
            var cpu = entity.Cpu;
            if (holder == caller || cpu < 0)
                return false;
            var sched = s_cpus[cpu];
            SpinLock.AcquireMasked(ref sched.Lock);

            // Settled: the holder runs on the entity, and is not between being handed it and placed on it.
            var settled = entity.Cpu == cpu && entity.Runner == holder && holder.Entity == entity
                && !(holder.State == ThreadState.Ready && !entity.IsQueued && sched.Current != holder);
            var chained = false;
            for (var t = holder; settled && t != null; t = t.Lender)
            {
                if (t == caller)
                {
                    chained = true;
                    break;
                }
            }

            var recalled = false;
            KernelThread answered = null;
            if (chained)
            {
                SpinLock.AcquireMasked(ref Ipc.IpcCalls.ReplyLock);
                if (caller.IpcWaiting == (int)Ipc.IpcWait.AwaitingReply)
                {
                    // The holder answered its own caller already, and only the loan's return, which will not come now, would have run it
                    // (#170). Every other thread of the chain still waits for the one after it.
                    if (holder.Lender != caller && holder.Lender.IpcWaiting == (int)Ipc.IpcWait.None)
                    {
                        answered = holder.Lender;
                        answered.AddReference();
                    }

                    RecallLocked(sched, caller, holder, entity);
                    recalled = true;
                }

                SpinLock.ReleaseMasked(ref Ipc.IpcCalls.ReplyLock);
            }

            var running = recalled && sched.Current == holder;
            if (running)
                sched.Local->PreemptRequested = 1;
            SpinLock.ReleaseMasked(ref sched.Lock);
            if (answered != null)
                WakeAndRelease(answered, switchHere: false);
            if (!recalled)
                return false;

            Interlocked.Add(ref s_recalls, 1);
            if (running && cpu != Cpus.CurrentIndex)
                Ipi.Send(cpu, IpiReason.Reschedule);
            Place(caller, switchHere: false);
            return true;
        }

        // Both locks held: the holder runs on its own entity from now on, as does every server between it and the caller; the
        // entity, off every queue, is the caller's again, and its call ends.
        private static void RecallLocked(CpuSched sched, KernelThread caller, KernelThread holder, SchedEntity entity)
        {
            var now = Now;
            sched.Queue.Account(now);
            var own = holder.OwnEntity;
            own.Affinity = holder.Affinity;
            if (sched.Current == holder)
            {
                sched.Queue.Dequeue(entity);
                sched.Queue.Enqueue(own, now);
                sched.Queue.SetCurrent(own, now);
            }
            else if (entity.IsQueued)
            {
                sched.Queue.Dequeue(entity);
                sched.Queue.Enqueue(own, now);
            }
            else
            {
                own.Cpu = sched.Cpu;
            }

            Interlocked.MemoryBarrier();
            holder.Entity = own;
            for (var t = holder; t != caller;)
            {
                var next = t.Lender;
                t.Lender = null;
                if (t != holder)
                {
                    // Blocked for its own reply, or just answered (Recall wakes it), with no entity: its own comes back, off every queue.
                    t.OwnEntity.Affinity = t.Affinity;
                    t.OwnEntity.Cpu = sched.Cpu;
                    Interlocked.MemoryBarrier();
                    t.Entity = t.OwnEntity;
                }

                t = next;
            }

            entity.Runner = caller;
            entity.Affinity = caller.Affinity;
            caller.Entity = entity;
            caller.State = ThreadState.Ready;
            DropReply(caller);
        }
    }
}
