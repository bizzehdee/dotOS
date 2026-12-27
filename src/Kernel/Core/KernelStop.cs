using DotKernel.Abi;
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
            StopTheRest();
            HalPlatform.Reset(Interrupts.InterruptStartup.Platform);
            Fail("the machine could not be restarted");
        }

        /// <summary>
        /// Turns the machine off (#79), with what the firmware's <c>\_S5</c> gave where the platform needs it. When the platform cannot, it says
        /// that a person may, and halts.
        /// </summary>
        public static unsafe void PowerOff(ulong sleepType)
        {
            KernelLog.WriteLine("turning the machine off");
            StopTheRest();
            HalPlatform.PowerOff(Interrupts.InterruptStartup.Platform, sleepType != MachineSleepType.None, MachineSleepType.A(sleepType), MachineSleepType.B(sleepType));
            KernelLog.WriteLine("it is now safe to turn the machine off");
            Stop(EmulatorExit.Failure);
        }

        // Nothing else runs while the hardware takes its time, or after it did not do it.
        private static void StopTheRest()
        {
            HalCpu.DisableInterrupts();
            Smp.Cpus.StopOthers();
        }

        public static void Stop(EmulatorExit status)
        {
            if (TestMode.Enabled)
                HalPlatform.ExitEmulator(status);
            HalCpu.Halt();
        }
    }
}
