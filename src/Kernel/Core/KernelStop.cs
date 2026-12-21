using DotKernel.Core.Debug;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core
{
    // How boot ends: in test mode by ending QEMU with a status the tests read, otherwise by halting.
    internal static class KernelStop
    {
        public static void Succeed() => Stop(EmulatorExit.Success);

        // Prints "boot stopped: <reason>" and stops with the failure status.
        public static void Fail(string reason)
        {
            KernelLog.Write("boot stopped: ");
            KernelLog.WriteLine(reason);
            Stop(EmulatorExit.Failure);
        }

        /// <summary>
        /// Restarts the machine (#58): Init died, or lost the core of the system. Prints "restarting the machine: <reason>";
        /// if the platform cannot reset, it says so and stops with the failure status.
        /// </summary>
        public static unsafe void Restart(string reason)
        {
            KernelLog.Write("restarting the machine: ");
            KernelLog.WriteLine(reason);
            HalPlatform.Reset(Interrupts.InterruptStartup.Platform);
            Fail("the machine could not be restarted");
        }

        public static void Stop(EmulatorExit status)
        {
            if (TestMode.Enabled)
                HalPlatform.ExitEmulator(status);
            HalCpu.Halt();
        }
    }
}
