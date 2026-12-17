using System.Runtime.CompilerServices;
using System.Threading;
using DotKernel.Core.Debug;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Sync
{
    /// <summary>
    /// The kernel's spinlock: a ticket lock (plan M5, §21), so waiters get the lock in the order they
    /// asked. A struct, so locks can live in statics before the heap exists; every operation takes it by
    /// <c>ref</c>, which C# refuses for a readonly field, so no caller can lock a copy by mistake.
    /// </summary>
    /// <remarks>
    /// Ordering (docs/toolchain.md, "Atomics and locks"): taking a ticket is an atomic add, a full barrier
    /// on every architecture; the wait reads <c>serving</c> with <c>HalCpu.LoadAcquire</c>, so nothing in
    /// the critical section is performed before the lock is held; the release writes it with
    /// <c>Volatile.Write</c>, a release, so everything in the critical section is visible first. The
    /// counters wrap modulo 2³², which equality comparison survives.
    /// </remarks>
    internal struct SpinLock
    {
        private int _next;
        private int _serving;

        /// <summary>
        /// Masks interrupts, then waits for the lock. An interrupt handler (or, from the scheduler on, a
        /// preempting thread) on this CPU could otherwise wait forever for a lock its own CPU holds.
        /// </summary>
        public static InterruptState Acquire(ref SpinLock spinLock)
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            Wait(ref spinLock);
            return state;
        }

        /// <summary>Releases the lock, then restores the interrupt state <see cref="Acquire"/> returned.</summary>
        public static void Release(ref SpinLock spinLock, InterruptState state)
        {
            Unlock(ref spinLock);
            HalCpu.RestoreInterrupts(state);
        }

        /// <summary>Waits for the lock in code that already runs with interrupts masked; panics if they are not.</summary>
        public static void AcquireMasked(ref SpinLock spinLock)
        {
            if (HalCpu.InterruptsEnabled)
                Panic.Now("spinlock taken with interrupts enabled");
            Wait(ref spinLock);
        }

        public static void ReleaseMasked(ref SpinLock spinLock) => Unlock(ref spinLock);

        /// <summary>
        /// Takes the lock only if nobody holds or waits for it, with interrupts masked as by
        /// <see cref="Acquire"/>. For paths that must not wait, such as a panic.
        /// </summary>
        public static bool TryAcquire(ref SpinLock spinLock, out InterruptState state)
        {
            state = HalCpu.SaveAndDisableInterrupts();
            var serving = HalCpu.LoadAcquire(ref spinLock._serving);
            if (Interlocked.CompareExchange(ref spinLock._next, unchecked(serving + 1), serving) == serving)
                return true;

            HalCpu.RestoreInterrupts(state);
            return false;
        }

        // Out of line, so the loop is not copied into every caller, and the integration tests can read the
        // instructions that order it (LockCodeGenerationTests).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Wait(ref SpinLock spinLock)
        {
            var ticket = unchecked(Interlocked.Add(ref spinLock._next, 1) - 1);
            while (HalCpu.LoadAcquire(ref spinLock._serving) != ticket)
                HalCpu.SpinWaitHint();
        }

        private static void Unlock(ref SpinLock spinLock)
        {
            // Only the holder writes `serving`, so its own read needs no ordering. With every ticket
            // served, nobody holds the lock: releasing it would hand it to the next waiter early.
            var serving = spinLock._serving;
            if (HalCpu.LoadAcquire(ref spinLock._next) == serving)
                Panic.Now("released a spinlock nobody holds");
            Volatile.Write(ref spinLock._serving, unchecked(serving + 1));
        }
    }
}
