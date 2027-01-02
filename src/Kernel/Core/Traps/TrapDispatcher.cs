using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DotKernel.Core.Debug;
using DotKernel.Core.Interrupts;
using DotKernel.Core.Ipc;
using DotKernel.Core.Mm;
using DotKernel.Core.Smp;
using DotKernel.Core.Syscalls;
using DotKernel.Core.Threading;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Traps
{
    // Where every architecture's trap stubs land. A trap that returns from here goes back to the code it
    // interrupted, with every register, FP/SIMD included, as the trap found it; any other trap panics.
    internal static unsafe class TrapDispatcher
    {
        // Before per-CPU data exists; after, each CPU's CpuLocal.HandlingTrap.
        private static int s_handlingEarly;

        /// <summary>
        /// Set only by the trap test scenario (<c>Core/Boot/TrapScenarios.cs</c>). While it is set, a
        /// breakpoint calls it and then carries on after the breakpoint instead of panicking.
        /// </summary>
        public static delegate*<void> BreakpointHook { get; set; }

        [UnmanagedCallersOnly(EntryPoint = "dk_trap_dispatch")]
        private static void Dispatch(TrapFrame* frame)
        {
            // A fault while decoding a fault would recurse until the stack is gone; stop at once.
            var handling = Cpus.Ready ? &HalCpu.CpuLocal->HandlingTrap : (int*)Unsafe.AsPointer(ref s_handlingEarly);
            if (*handling != 0)
            {
                KernelLog.StopBuffering();
                KernelLog.WriteLine();
                KernelLog.WriteLine("boot stopped: trap while handling a trap");
                KernelStop.Stop(EmulatorExit.Failure);
            }

            *handling = 1;
            var trap = HalTrap.Decode(frame);
            // A user thread's registers are in the frame its last trap from user mode saved (#41: thread state).
            var fromUser = HalTrap.FromUser(frame);
            var stepped = false;
            if (fromUser)
            {
                var thread = Scheduler.Current;
                thread.UserFrame = frame;
                stepped = SingleStep.LeftUser(thread, frame, trap.Kind);
                if (trap.Kind == TrapKind.Breakpoint)
                {
                    HalTrap.RestartBreakpoint(frame);
                    trap = HalTrap.Decode(frame);
                }
            }

            if (trap.Kind == TrapKind.Interrupt)
            {
                // A fault in a handler should panic with its own backtrace, not stop as a nested trap.
                *handling = 0;
                InterruptDispatcher.Handle(frame);

                // On its way back to user mode a suspended thread stops (#41), and one asked to exit ends here instead (#29).
                if (fromUser)
                    ReturnToUser(frame);
                return;
            }

            if (trap.Kind == TrapKind.Syscall)
            {
                // A syscall may block or yield, and a fault in its handler should panic with its own backtrace.
                *handling = 0;
                HalCpu.EnableInterrupts();
                SyscallDispatcher.Dispatch(frame);
                HalCpu.DisableInterrupts();

                // The call was the instruction to step (#194): this is its end, whatever the CPU would do about it.
                if (stepped)
                {
                    var end = new TrapInfo(TrapKind.Step, trap.Name, trap.CodeName, trap.Code, trap.ProgramCounter);
                    if (!ExceptionPorts.Handle(frame, end))
                        ProcessFaults.Kill(frame, end);
                }

                ReturnToUser(frame);
                return;
            }

            // An access made for firmware's code found no device (#63): it says so and the kernel carries on.
            if (!fromUser && PhysicalAccess.TryAbandon(frame))
            {
                *handling = 0;
                return;
            }

            // A fault in user mode goes to its exception port, whose handler may resume it (#41); otherwise it ends only its
            // process (#31), and the kernel carries on.
            if (fromUser)
            {
                *handling = 0;

                // A step that nobody asked for (#194): an x64 program set the trap flag itself. It gets nothing by that.
                var stray = trap.Kind == TrapKind.Step && !stepped;
                if (stray)
                    HalTrap.PauseStep(frame, ended: true);
                if (stray || ExceptionPorts.Handle(frame, trap))
                {
                    ReturnToUser(frame);
                    return;
                }

                ProcessFaults.Kill(frame, trap);
            }

            var hook = BreakpointHook;
            if (trap.Kind == TrapKind.Breakpoint && hook != null)
            {
                hook();
                HalTrap.ResumePastBreakpoint(frame);
                *handling = 0;
                return;
            }

            // x64: the page fault into a guard could not be pushed onto the stack that overflowed, so it
            // became a double fault on IST1. arm64 and riscv64 catch it at trap entry (ReportStackOverflow).
            var guardHit = (trap.Kind == TrapKind.MemoryFault || trap.Kind == TrapKind.DoubleFault)
                && trap.HasAddress && KernelStacks.IsGuard(trap.Address);
            Panic.FromTrap(frame, trap, guardHit ? "kernel stack overflow" : "unhandled trap");
        }

        // Interrupts masked, about to return to user mode.
        private static void ReturnToUser(TrapFrame* frame)
        {
            ThreadControl.StopIfSuspended();
            Scheduler.ExitIfRequested();
            SingleStep.ReturnsToUser(Scheduler.Current, frame);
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
