using System.Runtime.InteropServices;
using DotKernel.Core.Debug;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Traps
{
    // Where every architecture's trap stubs land. In M1 every trap is fatal: it becomes a panic.
    internal static unsafe class TrapDispatcher
    {
        private static bool s_handling;

        [UnmanagedCallersOnly(EntryPoint = "dk_trap_dispatch")]
        private static void Dispatch(TrapFrame* frame)
        {
            // A fault while decoding a fault would recurse until the stack is gone; stop at once.
            if (s_handling)
            {
                KernelLog.WriteLine();
                KernelLog.WriteLine("boot stopped: trap while handling a trap");
                KernelStop.Stop(EmulatorExit.Failure);
            }

            s_handling = true;
            var trap = HalTrap.Decode(frame);
            Panic.FromTrap(frame, trap);
        }
    }
}
