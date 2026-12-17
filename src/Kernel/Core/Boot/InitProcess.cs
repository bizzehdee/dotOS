using DotKernel.Core.Debug;
using DotKernel.Core.Elf;
using DotKernel.Core.Interrupts;
using DotKernel.Core.Threading;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Boot
{
    /// <summary>
    /// Starts Init, the first user process (#30): runs `init` from the initrd (<see cref="UserProgram"/>, at a random
    /// base, #32), waits for it and reports how it ended. A load that fails stops boot with the loader's reason. The
    /// kernel is Init's supervisor until M7: it reports and keeps going (decided 2026-12-17; the reboot-on-Init-death
    /// policy arrives with supervision in M9).
    /// </summary>
    internal static unsafe class InitProcess
    {
        public static void Run(string arguments)
        {
            if (InterruptStartup.Available)
                HalCpu.EnableInterrupts();
            UserProgram.WriteReport();

            var bytes = stackalloc byte[arguments.Length + 1];
            for (var i = 0; i < arguments.Length; i++)
                bytes[i] = (byte)arguments[i];
            if (!UserProgram.Run("init", bytes, arguments.Length, out var exit, out var error))
                Stop(Initrd.TryFind("init", out _, out _) ? ElfLoader.Describe(error) : "the initrd holds no init");

            if (exit.End == ProcessEnd.Faulted)
            {
                KernelLog.Write("init was killed: ");
                KernelLog.WriteLine(exit.Trap.Name);
            }
            else
            {
                KernelLog.Write("init exited with status ");
                KernelLog.WriteDecimal(exit.Code);
                KernelLog.WriteLine();
            }

            var check = Scheduler.Create("after-init", &AfterInit, 0);
            Scheduler.Start(check);
            Scheduler.Join(check);
            KernelLog.WriteLine("kernel still running after init ended");
        }

        // Proof that the kernel still schedules work: a thread that sleeps and returns.
        private static void AfterInit(nint unused) => Scheduler.Sleep(10_000_000);

        private static void Stop(string reason)
        {
            KernelLog.Write("boot stopped: init: ");
            KernelLog.WriteLine(reason);
            KernelStop.Stop(EmulatorExit.Failure);
        }
    }
}
