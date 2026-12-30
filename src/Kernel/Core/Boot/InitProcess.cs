using DotOS.Abi;
using DotKernel.Core.Debug;
using DotKernel.Core.Elf;
using DotKernel.Core.Interrupts;
using DotKernel.Core.Threading;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Boot
{
    /// <summary>
    /// Starts Init, the first user process (#30): runs `init` from the initrd (<see cref="UserProgram"/>, at a random
    /// base, #32) with a read-only copy of the initrd to start the system's programs from (#48), waits for it and
    /// reports how it ended. A load that fails stops boot with the loader's reason. The kernel is Init's supervisor
    /// until M7: it reports and keeps going (decided 2026-12-17; the reboot-on-Init-death policy arrives with
    /// supervision in M9).
    /// </summary>
    internal static unsafe class InitProcess
    {
        /// <summary>
        /// Init's argument string for a test scenario: <c>crash</c> (#31), <c>name-tests</c> to run the Name subsystem's
        /// tests (#48), <c>subsystem-tests</c> to run those of Process, Input, Time and Console (#56),
        /// <c>boot-test</c> for any other test boot, or nothing for a normal boot, which Init never ends (#149).
        /// </summary>
        public static string ArgumentsFor(bool crash, bool nameTests, bool subsystemTests) =>
            crash ? "crash" : nameTests ? "name-tests" : subsystemTests ? "subsystem-tests" : TestMode.Enabled ? "boot-test"
            : CommandLine.HasToken("dk.console") ? "console" : "";

        public static void Run(string arguments)
        {
            if (InterruptStartup.Available)
                HalCpu.EnableInterrupts();
            UserProgram.WriteReport();

            var bytes = stackalloc byte[arguments.Length + 1];
            for (var i = 0; i < arguments.Length; i++)
                bytes[i] = (byte)arguments[i];
            if (!UserProgram.RunWithInitrd("init", bytes, arguments.Length, out var exit, out var error))
                Stop(Initrd.TryFind("init", out _, out _) ? ElfLoadErrors.Describe(error) : "the initrd holds no init");

            if (exit.End == ProcessEnd.Faulted)
            {
                KernelLog.Write("init was killed: ");
                KernelLog.WriteLine(exit.Trap.Name);
                KernelStop.Restart("init died");          // nothing supervises the supervisors (#58)
            }
            else if (exit.End == ProcessEnd.Killed)
            {
                KernelLog.WriteLine("init was killed");
                KernelStop.Restart("init died");
            }
            else
            {
                KernelLog.Write("init exited with status ");
                KernelLog.WriteDecimal(exit.Code);
                KernelLog.WriteLine();
                if (exit.Code == InitExit.CoreLoss)
                    KernelStop.Restart("init lost the core of the system");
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
