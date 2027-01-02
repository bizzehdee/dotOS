using DotKernel.Core.Sync;
using DotKernel.Hal.Contracts;
using DotOS.Abi;

namespace DotKernel.Core.Threading
{
    /// <summary>Where a thread is with a step that a debugger asked for (#194).</summary>
    internal enum StepState
    {
        None = 0,

        /// <summary>The next return to the program begins it.</summary>
        Asked = 1,

        /// <summary>The CPU was told. An interrupt may have come before the instruction ran; then it goes on at the next return.</summary>
        Running = 2,
    }

    /// <summary>
    /// Runs a thread for one instruction (#194). The CPU steps only from just before it returns to the program until the program's next
    /// trap, so that neither the kernel nor another thread is stepped. The end goes to the exception port as a <see cref="ExceptionKind.Step"/>.
    /// Only the thread itself changes its state, except that <see cref="Ask"/> does while it is stopped.
    /// </summary>
    internal static unsafe class SingleStep
    {
        /// <summary>
        /// ThreadStep(thread): once it goes on, the thread runs one instruction. <see cref="Status.WouldBlock"/> unless it is suspended or held
        /// in an exception; <see cref="Status.NotImplemented"/> where the CPU cannot. Not for a thread of the caller's own process.
        /// </summary>
        public static Status Ask(KernelThread self, ulong handle)
        {
            if (!HalTrap.CanStep)
                return Status.NotImplemented;
            var status = ThreadControl.Find(self, handle, out var target);
            if (status != Status.Ok)
                return status;
            if (target.Process == self.Process)
            {
                target.Release();
                return Status.InvalidArgument;
            }

            var state = SpinLock.Acquire(ref ThreadControl.Lock);
            var held = ThreadControl.IsHeld(target);

            // One that an interrupt cut short is still to be reported, and stays as it is.
            if (held && target.Step == StepState.None)
                target.Step = StepState.Asked;
            SpinLock.Release(ref ThreadControl.Lock, state);
            target.Release();
            return held ? Status.Ok : Status.WouldBlock;
        }

        /// <summary>
        /// At every trap from user mode, interrupts masked: the CPU stops stepping. True when the step is over, which any trap but an
        /// interrupt ends.
        /// </summary>
        public static bool LeftUser(KernelThread thread, TrapFrame* frame, TrapKind trap)
        {
            if (thread.Step != StepState.Running)
                return false;
            var ended = trap != TrapKind.Interrupt;
            HalTrap.PauseStep(frame, ended);
            if (ended)
                thread.Step = StepState.None;
            return ended;
        }

        /// <summary>Last before every return to user mode, interrupts masked: the CPU begins a step, or goes on with it.</summary>
        public static void ReturnsToUser(KernelThread thread, TrapFrame* frame)
        {
            if (thread.Step == StepState.None)
                return;
            HalTrap.BeginStep(frame, thread.Step == StepState.Asked);
            thread.Step = StepState.Running;
        }
    }
}
