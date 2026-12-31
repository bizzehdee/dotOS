using System.Threading;
using DotKernel.Core.Mm;
using DotKernel.Core.Power;
using DotKernel.Core.Threading;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Smp
{
    /// <summary>
    /// IPIs (#24): the HAL has one per architecture, and the reason travels as bits in the target's
    /// <c>CpuLocal</c>, set atomically (a full barrier) before the HAL signals it.
    /// </summary>
    internal static unsafe class Ipi
    {
        public static void Send(int cpu, IpiReason reason)
        {
            var local = Cpus.Local(cpu);
            long seen;
            do
            {
                seen = HalCpu.LoadAcquire(ref local->PendingIpis);
            }
            while (Interlocked.CompareExchange(ref local->PendingIpis, seen | (long)reason, seen) != seen);
            HalSmp.SendIpi(cpu);
        }

        /// <summary>Takes this CPU's pending reasons, all at once.</summary>
        public static IpiReason Take() => (IpiReason)Interlocked.Exchange(ref HalCpu.CpuLocal->PendingIpis, 0);

        /// <summary>Takes one reason if it is pending, leaving the others; for a CPU that polls while it waits.</summary>
        public static bool TakeOne(IpiReason reason)
        {
            var local = HalCpu.CpuLocal;
            long seen;
            do
            {
                seen = HalCpu.LoadAcquire(ref local->PendingIpis);
                if ((seen & (long)reason) == 0)
                    return false;
            }
            while (Interlocked.CompareExchange(ref local->PendingIpis, seen & ~(long)reason, seen) != seen);
            return true;
        }

        /// <summary>From the interrupt path, interrupts masked.</summary>
        public static void Handle()
        {
            var reasons = Take();
            if ((reasons & IpiReason.Stop) != 0)
                Cpus.StopHere();
            if ((reasons & IpiReason.TlbShootdown) != 0)
                TlbShootdown.Serve();
            if ((reasons & IpiReason.Ping) != 0)
                Cpus.CountPing();
            if ((reasons & IpiReason.PowerProfile) != 0)
                CpuPower.ApplyHere();
            if ((reasons & IpiReason.Reschedule) != 0)
                Scheduler.RequestPreempt();
        }
    }
}
