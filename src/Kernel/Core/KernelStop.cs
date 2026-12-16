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

        public static void Stop(EmulatorExit status)
        {
            if (TestMode.Enabled)
                HalPlatform.ExitEmulator(status);
            HalCpu.Halt();
        }
    }
}
