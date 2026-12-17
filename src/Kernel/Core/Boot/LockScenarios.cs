using DotKernel.Core.Debug;
using DotKernel.Core.Interrupts;
using DotKernel.Core.Sync;
using DotKernel.Core.Time;

namespace DotKernel.Core.Boot
{
    // The spinlock on one CPU (#27). spinlock: Acquire masks interrupts and Release restores whatever was
    // there before; TryAcquire fails while the lock is held; and while it is held the 10 ms tick really is
    // held off, then arrives after the release. spinlock-unmasked: AcquireMasked with interrupts on panics.
    // Several CPUs contending for one lock arrive with SMP (#24).
    internal static class LockScenarios
    {
        private const ulong HoldNanoseconds = 35_000_000;

        private static SpinLock s_lock;

        public static void Run()
        {
            if (!InterruptStartup.Available)
                KernelStop.Fail("interrupts are not available");

            HalCpu.EnableInterrupts();
            var state = SpinLock.Acquire(ref s_lock);
            if (!state.WereEnabled || HalCpu.InterruptsEnabled)
                KernelStop.Fail("Acquire did not mask interrupts");
            if (SpinLock.TryAcquire(ref s_lock, out _))
                KernelStop.Fail("TryAcquire took a held lock");
            if (HalCpu.InterruptsEnabled)
                KernelStop.Fail("a failed TryAcquire enabled interrupts");
            SpinLock.Release(ref s_lock, state);
            if (!HalCpu.InterruptsEnabled)
                KernelStop.Fail("Release did not restore enabled interrupts");

            HalCpu.DisableInterrupts();
            state = SpinLock.Acquire(ref s_lock);
            SpinLock.Release(ref s_lock, state);
            if (state.WereEnabled || HalCpu.InterruptsEnabled)
                KernelStop.Fail("Release enabled interrupts that were masked before Acquire");
            SpinLock.AcquireMasked(ref s_lock);
            SpinLock.ReleaseMasked(ref s_lock);
            KernelLog.WriteLine("spinlock: masks and restores interrupts; try-acquire fails while held");

            // Interrupts stay masked from here, so no tick is taken between reading the count and taking the
            // lock. While held, the timer fires but cannot be taken; the release lets it in.
            Tick.Start();
            state = SpinLock.Acquire(ref s_lock);
            var before = Tick.Count;
            var until = Clock.Nanoseconds + HoldNanoseconds;
            while (Clock.Nanoseconds < until)
            {
            }

            var whileHeld = Tick.Count - before;
            SpinLock.Release(ref s_lock, state);
            HalCpu.EnableInterrupts();
            until = Clock.Nanoseconds + HoldNanoseconds;
            while (Clock.Nanoseconds < until && Tick.Count == before)
                HalCpu.SpinWaitHint();

            HalCpu.DisableInterrupts();
            Tick.Stop();
            var afterRelease = Tick.Count - before;
            KernelLog.Write("spinlock: ");
            KernelLog.WriteDecimal(whileHeld);
            KernelLog.Write(" ticks while held for 35 ms, ");
            KernelLog.WriteDecimal(afterRelease);
            KernelLog.WriteLine(" after release");
            if (whileHeld != 0 || afterRelease == 0)
                KernelStop.Fail("the lock did not hold the tick off");
            KernelStop.Succeed();
        }

        public static void Unmasked()
        {
            HalCpu.EnableInterrupts();
            SpinLock.AcquireMasked(ref s_lock);
        }
    }
}
