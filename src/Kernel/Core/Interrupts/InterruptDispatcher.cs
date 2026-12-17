using DotKernel.Core.Debug;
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

        public static ulong SpuriousCount { get; private set; }

        /// <summary>
        /// Calls <paramref name="handler"/> with the line's number whenever it interrupts, and unmasks it.
        /// False when the table is full, the number is taken, or the controller cannot route it.
        /// </summary>
        public static bool TryRegister(IrqLine line, delegate*<uint, void> handler)
        {
            if (s_count == MaxHandlers || IndexOf(line.Number) >= 0)
                return false;

            s_table.Numbers[s_count] = line.Number;
            s_table.Handlers[s_count] = (nint)handler;
            s_count++;
            if (HalIrq.TryEnable(line))
                return true;

            s_count--;
            return false;
        }

        public static void Unregister(uint number)
        {
            var index = IndexOf(number);
            if (index < 0)
                return;

            HalIrq.Disable(number);
            s_count--;
            s_table.Numbers[index] = s_table.Numbers[s_count];
            s_table.Handlers[index] = s_table.Handlers[s_count];
        }

        public static void Handle(TrapFrame* frame)
        {
            var source = HalIrq.Acknowledge(frame);
            switch (source.Kind)
            {
                case InterruptKind.Timer:
                    Tick.OnTimer();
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

            // After the end-of-interrupt, so the controller can deliver the next one to whichever thread runs.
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
