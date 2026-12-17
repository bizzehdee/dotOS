using System.Threading;
using DotKernel.Core.Sched;
using DotKernel.Core.Sync;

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

        public static long DirectHandOvers => HalCpu.LoadAcquire(ref s_directHandOvers);

        public static long PlacedHandOvers => HalCpu.LoadAcquire(ref s_placedHandOvers);

        public static long DeferredHandOvers => HalCpu.LoadAcquire(ref s_deferredHandOvers);

        public static long TakenHandOvers => HalCpu.LoadAcquire(ref s_takenHandOvers);

        /// <summary>For the <c>ipc-pingpong-deferred</c> scenario only: <see cref="TryClaim"/> always fails, so every call is deferred.</summary>
        public static bool ForceDeferredHandOver { get; set; }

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
                    receiver.State = ThreadState.Ready;     // on no queue: only the claimer makes it run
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
        /// switched out, and returns true; otherwise the caller lends it as it blocks (<see cref="KernelThread.LendTo"/>), and the
        /// receiver must wait for it and then <see cref="AdoptLoan"/>.
        /// </summary>
        public static bool TakeLoan(KernelThread self, KernelThread caller)
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            SchedEntity taken = null;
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

                if (caller.State == ThreadState.Blocked && sched.Current != caller)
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
            return taken != null;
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
            var now = Now;
            local.Queue.Account(now);
            var lender = self.Lender;
            var entity = self.Entity;
            var own = self.OwnEntity;
            self.Lender = null;
            entity.Runner = lender;
            entity.Affinity = lender.Affinity;
            lender.Entity = entity;
            own.Cpu = local.Cpu;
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
            entity.Runner = self;
            entity.Affinity = self.Affinity;
            self.Entity = entity;
            self.Lender = lender;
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
            borrower.LoanPending = loan;
            borrower.LoanFrom = lender;
            Volatile.Write(ref borrower.LoanReady, 1);
            Interlocked.Add(ref s_deferredHandOvers, 1);
            Wake(borrower, switchHere: false);
        }

        // From Exit, lock held: an exiting borrower gives its entity back. Its lender stays blocked (its call completes with
        // PeerDied in #40) and holds the entity again, off every queue.
        private static void ReturnLoanOnExit(CpuSched local, KernelThread current)
        {
            var lender = current.Lender;
            if (lender == null)
                return;

            var entity = current.Entity;
            if (entity.IsQueued)
                local.Queue.Dequeue(entity);
            entity.Runner = lender;
            entity.Affinity = lender.Affinity;
            lender.Entity = entity;
            current.Lender = null;
            current.OwnEntity.Cpu = local.Cpu;
            current.Entity = current.OwnEntity;
        }
    }
}
