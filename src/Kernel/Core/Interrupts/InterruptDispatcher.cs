using DotKernel.Core.Debug;
using DotKernel.Core.Smp;
using DotKernel.Core.Sync;
using DotKernel.Core.Threading;
using DotKernel.Core.Time;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Interrupts
{
    // Where interrupt traps go: the timer to the tick, a device interrupt to the handler registered for
    // its number. A fixed table, so nothing allocates in interrupt context. Handlers run with interrupts
    // masked; there is no nesting.
    internal static unsafe class InterruptDispatcher
    {
        private const int MaxHandlers = 16;

        private static HandlerTable s_table;
        private static int s_count;
        private static SpinLock s_lock;     // registration; the handlers themselves run on the boot CPU

        public static ulong SpuriousCount { get; private set; }

        /// <summary>
        /// Calls <paramref name="handler"/> with the line's number whenever it interrupts, and unmasks it.
        /// False when the table is full, the number is taken, or the controller cannot route it.
        /// </summary>
        public static bool TryRegister(IrqLine line, delegate*<uint, void> handler)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var registered = false;
            if (s_count < MaxHandlers && IndexOf(line.Number) < 0)
            {
                s_table.Numbers[s_count] = line.Number;
                s_table.Handlers[s_count] = (nint)handler;
                s_count++;
                registered = HalIrq.TryEnable(line);
                if (!registered)
                    s_count--;
            }

            SpinLock.Release(ref s_lock, state);
            return registered;
        }

        /// <summary>Whether a handler is registered for <paramref name="number"/> (#54: such a line is not carved for a driver).</summary>
        public static bool IsRegistered(uint number)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var registered = IndexOf(number) >= 0;
            SpinLock.Release(ref s_lock, state);
            return registered;
        }

        public static void Unregister(uint number)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var index = IndexOf(number);
            if (index >= 0)
            {
                HalIrq.Disable(number);
                s_count--;
                s_table.Numbers[index] = s_table.Numbers[s_count];
                s_table.Handlers[index] = s_table.Handlers[s_count];
            }

            SpinLock.Release(ref s_lock, state);
        }

        public static void Handle(TrapFrame* frame)
        {
            var local = Cpus.Ready ? HalCpu.CpuLocal : null;
            if (local != null)
                local->InterruptDepth++;

            var source = HalIrq.Acknowledge(frame);
            switch (source.Kind)
            {
                case InterruptKind.Timer:
                    Scheduler.OnTimer();
                    HalIrq.Complete(source);
                    break;

                case InterruptKind.Ipi:
                    Ipi.Handle();
                    HalIrq.Complete(source);
                    break;

                case InterruptKind.Device:
                    var index = IndexOf(source.Number);
                    if (index >= 0)
                    {
                        ((delegate*<uint, void>)s_table.Handlers[index])(source.Number);
                    }
                    else
                    {
                        // Nobody asked for it, so it would only fire again.
                        HalIrq.Disable(source.Number);
                        KernelLog.Write("interrupt ");
                        KernelLog.WriteDecimal(source.Number);
                        KernelLog.WriteLine(" has no handler; disabled");
                    }

                    HalIrq.Complete(source);
                    break;

                default:
                    SpuriousCount++;
                    break;
            }

            // After the end-of-interrupt, so the controller can deliver the next one to whichever thread runs;
            // and out of interrupt context first, since the thread that resumes may not be in one.
            if (local != null)
                local->InterruptDepth--;
            Scheduler.PreemptIfRequested();
        }

        private static int IndexOf(uint number)
        {
            for (var i = 0; i < s_count; i++)
            {
                if (s_table.Numbers[i] == number)
                    return i;
            }

            return -1;
        }

        private struct HandlerTable
        {
            public fixed uint Numbers[MaxHandlers];
            public fixed long Handlers[MaxHandlers];
        }
    }
}
