using System.Runtime.InteropServices;
using DotKernel.Core.Debug;
using DotKernel.Core.Interrupts;
using DotKernel.Core.Mm;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Traps
{
    // Where every architecture's trap stubs land. A trap that returns from here goes back to the code it
    // interrupted, with every register, FP/SIMD included, as the trap found it; any other trap panics.
    internal static unsafe class TrapDispatcher
    {
        private static bool s_handling;

        /// <summary>
        /// Set only by the trap test scenario (<c>Core/Boot/TrapScenarios.cs</c>). While it is set, a
        /// breakpoint calls it and then carries on after the breakpoint instead of panicking.
        /// </summary>
        public static delegate*<void> BreakpointHook { get; set; }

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
            if (trap.Kind == TrapKind.Interrupt)
            {
                // A fault in a handler should panic with its own backtrace, not stop as a nested trap.
                s_handling = false;
                InterruptDispatcher.Handle(frame);
                return;
            }

            var hook = BreakpointHook;
            if (trap.Kind == TrapKind.Breakpoint && hook != null)
            {
                hook();
                HalTrap.ResumePastBreakpoint(frame);
                s_handling = false;
                return;
            }

            // x64: the page fault into a guard could not be pushed onto the stack that overflowed, so it
            // became a double fault on IST1. arm64 and riscv64 catch it at trap entry (ReportStackOverflow).
            var guardHit = (trap.Kind == TrapKind.MemoryFault || trap.Kind == TrapKind.DoubleFault)
                && trap.HasAddress && KernelStacks.IsGuard(trap.Address);
            Panic.FromTrap(frame, trap, guardHit ? "kernel stack overflow" : "unhandled trap");
        }

        /// <summary>
        /// arm64 and riscv64: the trap entry found that the frame it was about to save would land in a stack
        /// guard, saved nothing, and moved to the emergency stack (Hal/Arm64/TrapVectors.S,
        /// Hal/RiscV64/TrapEntry.S). The interrupted registers are lost; the trap's pc and fault address are not.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "dk_kernel_stack_overflow")]
        private static void ReportStackOverflow(ulong frameAddress, ulong programCounter, ulong faultAddress) =>
            Panic.StackOverflow(frameAddress, programCounter, faultAddress);
    }
}
