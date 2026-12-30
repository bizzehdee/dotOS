using System.Threading;
using DotKernel.Core.Mm;
using DotKernel.Core.Sched;
using DotKernel.Core.Smp;
using DotKernel.Core.Sync;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Threading
{
    /// <summary>
    /// CPUs that go and come back (#101). A CPU that is told to go takes no new work, and its idle thread, which is then all it runs, gives away what is
    /// queued and what sleeps on it. Only when nothing is left does it say, under its own lock, that it is gone. So what another CPU queued on it
    /// meanwhile is given away too, and what comes later sees that it is gone and goes elsewhere.
    /// </summary>
    internal static unsafe partial class Scheduler
    {
        // One bit for each CPU that takes work.
        private static long s_working;

        /// <summary>One bit for each CPU that takes work.</summary>
        public static ulong WorkingCpus => (ulong)HalCpu.LoadAcquire(ref s_working);

        /// <summary>From now on CPU <paramref name="cpu"/> gives its work away and then stops (<see cref="Cpus.LeaveHere"/>). Not for the CPU that booted.</summary>
        public static void RetireCpu(int cpu)
        {
            ChangeWorking(cpu, isWorking: false);
            Ipi.Send(cpu, IpiReason.Reschedule);
        }

        /// <summary>Makes a CPU that has stopped ready to start again at its idle thread. It takes work once that runs.</summary>
        [KernelAllocates]
        public static void PrepareCpu(int cpu)
        {
            var sched = s_cpus[cpu];
            var state = SpinLock.Acquire(ref sched.Lock);
            sched.Current = sched.Idle;
            sched.ActiveSpace = null;
            // The idle thread stopped where it was, and begins again.
            sched.Idle.SavedStackPointer = HalContext.PrepareStack(sched.Idle.StackBase + KernelStacks.StackBytes);
            sched.IsGone = false;
            SpinLock.Release(ref sched.Lock, state);
        }

        // On the CPU itself, by its idle thread as it begins.
        private static void TakeWork(int cpu) => ChangeWorking(cpu, isWorking: true);

        private static void ChangeWorking(int cpu, bool isWorking)
        {
            long seen;
            do
            {
                seen = HalCpu.LoadAcquire(ref s_working);
            }
            while (Interlocked.CompareExchange(ref s_working, isWorking ? seen | (1L << cpu) : seen & ~(1L << cpu), seen) != seen);
        }

        private static bool IsWorking(int cpu) => (WorkingCpus & (1UL << cpu)) != 0;

        // A thread that may run only on CPUs that are away runs on any other until one of them is back.
        private static bool MayRun(ulong affinity, int cpu)
        {
            var working = WorkingCpus;
            var allowed = affinity & working;
            return ((allowed != 0 ? allowed : working) & (1UL << cpu)) != 0;
        }

        // By the idle thread of a CPU that is to go, interrupts masked, no lock held. False while something came meanwhile: try again.
        private static bool TryGiveAwayWork(int cpu)
        {
            var local = s_cpus[cpu];
            while (true)
            {
                SpinLock.AcquireMasked(ref local.Lock);
                var entity = local.Queue.First;
                if (entity == null)
                    break;
                local.Queue.Account(Now);
                local.Queue.Dequeue(entity);
                var thread = (KernelThread)entity.Runner;
                SpinLock.ReleaseMasked(ref local.Lock);
                // On no queue and not running, it is this CPU's alone to place.
                Place(thread, switchHere: false);
            }

            SpinLock.ReleaseMasked(ref local.Lock);
            GiveAwaySleepers(local);

            SpinLock.AcquireMasked(ref local.Lock);
            var isDone = local.Queue.First == null && local.Sleepers == null;
            local.IsGone = isDone;
            SpinLock.ReleaseMasked(ref local.Lock);
            return isDone;
        }

        // To the CPU that booted, which never goes. Both locks at once, in order, so that a wake finds each thread on one of the two.
        private static void GiveAwaySleepers(CpuSched local)
        {
            var to = s_cpus[Cpus.BootIndex];
            var first = to.Cpu < local.Cpu ? to : local;
            var second = to.Cpu < local.Cpu ? local : to;
            SpinLock.AcquireMasked(ref first.Lock);
            SpinLock.AcquireMasked(ref second.Lock);
            var any = local.Sleepers != null;
            while (local.Sleepers != null)
            {
                var sleeper = local.Sleepers;
                local.Sleepers = sleeper.NextSleeper;
                sleeper.NextSleeper = null;
                sleeper.Entity.Cpu = to.Cpu;
                InsertSleeper(to, sleeper);
            }

            SpinLock.ReleaseMasked(ref second.Lock);
            SpinLock.ReleaseMasked(ref first.Lock);
            // It sets its timer for the first of them.
            if (any)
                Ipi.Send(to.Cpu, IpiReason.Reschedule);
        }
    }
}
