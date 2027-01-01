using System.Threading;
using DotKernel.Core.Smp;
using DotKernel.Core.Sync;
using DotKernel.Core.Threading;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Mm
{
    /// <summary>
    /// Drops stale kernel TLB entries on every CPU after an unmap (#24), and every entry of one user ASID before
    /// the ASID is reused (#29). It also has every CPU synchronise its instruction fetches with written code (#116), which
    /// takes the same request and wait on riscv64. arm64 broadcasts in hardware. On x64
    /// and riscv64 the requester sends each other CPU that uses the kernel's tables the shootdown IPI and waits
    /// until each has invalidated. Nobody waits here while holding another lock (a CPU spinning on that lock
    /// with interrupts masked could never answer), and a waiting CPU serves shootdowns sent to it, so two at
    /// once cannot deadlock. One request is in flight at a time.
    /// </summary>
    internal static unsafe class TlbShootdown
    {
        private const ulong PageBytes = 4096;

        private static SpinLock s_lock;
        private static ulong s_start;
        private static ulong s_pages;
        private static int s_asid = NoAsid;
        private static bool s_instructions;
        private static int s_remaining;

        private const int NoAsid = -1;

        public static ulong Requests { get; private set; }

        /// <summary>
        /// Invalidates <paramref name="pages"/> pages from <paramref name="start"/> on every CPU, this one
        /// included, and returns once all have. Called with no lock held.
        /// </summary>
        public static void Invalidate(ulong start, ulong pages)
        {
            if (HalMmu.InvalidatesEverywhere)
            {
                for (ulong i = 0; i < pages; i++)
                    HalMmu.InvalidateEverywhere(new VirtAddr(start + i * PageBytes));
                return;
            }

            for (ulong i = 0; i < pages; i++)
                HalMmu.InvalidateLocal(new VirtAddr(start + i * PageBytes));
            Broadcast(start, pages, NoAsid, instructions: false);
        }

        /// <summary>
        /// Drops every CPU's non-global TLB entries tagged <paramref name="asid"/>, this one included, and returns
        /// once all have (#29). Called with no lock held.
        /// </summary>
        public static void InvalidateAsid(int asid)
        {
            if (HalMmu.InvalidatesEverywhere)
            {
                HalMmu.InvalidateAsidEverywhere(asid);
                return;
            }

            HalMmu.InvalidateAsidLocal(asid);
            Broadcast(0, 0, asid, instructions: false);
        }

        /// <summary>
        /// Has every CPU, this one included, drop instructions it fetched before now (#116), and returns once all have. For
        /// <see cref="InstructionCache"/>, once the code is cleaned. Called with no lock held.
        /// </summary>
        public static void SynchroniseInstructions()
        {
            HalMmu.SynchroniseInstructions();
            if (!HalMmu.SynchronisesInstructionsEverywhere)
                Broadcast(0, 0, NoAsid, instructions: true);
        }

        /// <summary>
        /// The same for code that may be running now (#193): every CPU goes through an interrupt or a serialising instruction as well,
        /// as dropping its caches says nothing about what it has decoded already.
        /// </summary>
        public static void SynchroniseRunningInstructions()
        {
            HalMmu.SynchroniseInstructions();
            Broadcast(0, 0, NoAsid, instructions: true);
        }

        // Asks every other CPU that uses the kernel's tables to serve the request, and waits until all have.
        private static void Broadcast(ulong start, ulong pages, int asid, bool instructions)
        {
            if (!Cpus.Ready || Cpus.Count == 1)
                return;

            InterruptState state;
            while (!SpinLock.TryAcquire(ref s_lock, out state))
                ServeIfAsked();

            // Picked once: one that comes back (#101) after it was not counted may not be asked either, or its answer is one too many (#236).
            var self = Cpus.CurrentIndex;
            var targets = 0UL;
            var count = 0;
            for (var i = 0; i < Cpus.Count; i++)
            {
                if (i == self || HalCpu.LoadAcquire(ref Cpus.Local(i)->TablesActive) == 0)
                    continue;
                targets |= 1UL << i;
                count++;
            }

            s_start = start;
            s_pages = pages;
            s_asid = asid;
            s_instructions = instructions;
            Volatile.Write(ref s_remaining, count);
            Requests++;
            for (var i = 0; i < Cpus.Count; i++)
            {
                if ((targets & (1UL << i)) != 0)
                    Ipi.Send(i, IpiReason.TlbShootdown);
            }

            while (HalCpu.LoadAcquire(ref s_remaining) != 0)
            {
                ServeIfAsked();
                HalCpu.SpinWaitHint();
            }

            SpinLock.Release(ref s_lock, state);
        }

        /// <summary>
        /// This CPU stops (#101) and is asked for nothing from now on. Under the lock, so that no request counts on it. Interrupts masked. After this
        /// it may touch only what the kernel never unmaps.
        /// </summary>
        public static void LeaveHere()
        {
            InterruptState state;
            while (!SpinLock.TryAcquire(ref s_lock, out state))
                ServeIfAsked();
            Volatile.Write(ref HalCpu.CpuLocal->TablesActive, 0);
            SpinLock.Release(ref s_lock, state);
        }

        /// <summary>
        /// On a target, from the IPI or while it waits itself: invalidates the request's pages, reloads its current process's
        /// I/O permission bitmap (#54: ports closed in a process are closed everywhere once every target has served), and
        /// says so. Reloading copies only a bitmap that changed.
        /// </summary>
        public static void Serve()
        {
            var start = s_start;
            var pages = s_pages;
            var asid = s_asid;
            if (s_instructions)
                HalMmu.SynchroniseInstructions();
            if (asid != NoAsid)
                HalMmu.InvalidateAsidLocal(asid);
            for (ulong i = 0; i < pages; i++)
                HalMmu.InvalidateLocal(new VirtAddr(start + i * PageBytes));
            var process = Scheduler.Current?.Process;
            if (process != null)
                HalCpu.SetIoPermissions(process.IoBitmap, process.IoBitmapKey);
            Interlocked.Add(ref s_remaining, -1);
        }

        /// <summary>
        /// On a CPU that starts, once it takes interrupts from others: what it was asked before that is still to be served, as that interrupt was lost (#236).
        /// </summary>
        public static void ServeMissed() => ServeIfAsked();

        // A shootdown sent to this CPU while it waits, possibly with interrupts masked. Masked from taking the request until it is served (#162):
        // a thread preempted in between leaves everybody waiting for it, and one that goes on on another CPU serves it on the wrong one.
        private static void ServeIfAsked()
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            if (Ipi.TakeOne(IpiReason.TlbShootdown))
                Serve();
            HalCpu.RestoreInterrupts(state);
        }
    }
}
