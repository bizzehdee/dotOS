using DotKernel.Core.Debug;
using DotKernel.Core.Interrupts;
using DotKernel.Core.Time;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Boot
{
    // M4's exit scenarios. tick: the one-shot timer, re-armed from its own interrupt, gives ten 10 ms
    // ticks, each logged with the clock's time when it arrived. serial-receive: the console UART's receive interrupt
    // arrives through the interrupt controller; the test harness types "dk\n" once it sees the
    // waiting line. The UART handler is temporary, as the plan says, until drivers arrive (M9).
    internal static unsafe class InterruptScenarios
    {
        private const ulong TickCount = 10;
        private const ulong MinimumTickGap = 9_000_000;
        private const ulong NanosecondsPerMillisecond = 1_000_000;
        private const ulong SerialTimeout = 30_000_000_000;
        private const string Expected = "dk\n";

        private static int s_matched;
        private static bool s_received;

        public static void PeriodicTick()
        {
            RequireInterrupts();
            var start = Clock.Nanoseconds;
            var last = start;
            ulong seen = 0;
            Tick.Start();
            while (seen < TickCount)
            {
                HalCpu.WaitForInterrupt();
                if (Tick.Count == seen)
                    continue;

                // When the tick arrived, not when this loop noticed it: a busy host can delay the loop.
                seen = Tick.Count;
                var now = (ulong)Tick.LastArrival;
                KernelLog.Write("tick ");
                KernelLog.WriteDecimal(seen);
                KernelLog.Write(" at ");
                KernelLog.WriteDecimal((now - start) / NanosecondsPerMillisecond);
                KernelLog.WriteLine(" ms");
                if (now - last < MinimumTickGap)
                    KernelStop.Fail("a tick came early");
                last = now;
            }

            Tick.Stop();
            KernelLog.Write("tick: ");
            KernelLog.WriteDecimal(seen);
            KernelLog.Write(" ticks in ");
            KernelLog.WriteDecimal((last - start) / NanosecondsPerMillisecond);
            KernelLog.WriteLine(" ms");
            KernelStop.Succeed();
        }

        public static void SerialReceive()
        {
            RequireInterrupts();
            if (!InterruptStartup.TryStartSerialReceive(out var line))
                KernelStop.Fail("no serial receive interrupt on this platform");
            if (!InterruptDispatcher.TryRegister(line, &OnSerial))
                KernelStop.Fail("could not route the serial port's interrupt");

            // The tick wakes the wait loop, so the timeout is noticed even if no byte ever arrives.
            var deadline = Clock.Nanoseconds + SerialTimeout;
            Tick.Start();
            KernelLog.WriteLine("serial-receive: waiting");
            while (!s_received)
            {
                if (Clock.Nanoseconds > deadline)
                    KernelStop.Fail("serial-receive: nothing received");
                HalCpu.WaitForInterrupt();
            }

            Tick.Stop();
            InterruptDispatcher.Unregister(line.Number);
            KernelLog.WriteLine("serial-receive: done");
            KernelStop.Succeed();
        }

        private static void OnSerial(uint number)
        {
            while (HalPlatform.TryReadSerial(out var value))
            {
                KernelLog.Write("serial-receive: byte ");
                KernelLog.WriteHex(value, 2);
                KernelLog.Write(" on irq ");
                KernelLog.WriteDecimal(number);
                KernelLog.WriteLine();

                s_matched = value == Expected[s_matched] ? s_matched + 1 : value == Expected[0] ? 1 : 0;
                if (s_matched == Expected.Length)
                    s_received = true;
            }
        }

        private static void RequireInterrupts()
        {
            if (!InterruptStartup.Available)
                KernelStop.Fail("interrupts are not available");
        }
    }
}
