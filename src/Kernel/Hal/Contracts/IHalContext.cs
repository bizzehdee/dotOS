namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// Thread contexts (plan §3.1): a new thread's first frame and the switch between kernel threads. A
    /// switch is an ordinary call, so it keeps only what the ABI says a call preserves; a thread preempted
    /// by an interrupt keeps everything else in its trap frame, on its own stack (plan §21, 2026-12-17).
    /// </summary>
    internal unsafe interface IHalContext
    {
        /// <summary>
        /// log2 of the kernel stack size the trap entry assumes when it checks for overflow: every kernel
        /// stack lies where this address bit is 1, above a guard where it is 0 (Core/Mm/KernelStackLayout).
        /// </summary>
        static abstract int StackSizeShift { get; }

        /// <summary>
        /// Lays out, below <paramref name="stackTop"/>, a frame that the first <see cref="Switch"/> into it
        /// resumes in the architecture's thread trampoline, which calls the kernel's <c>dk_thread_entry</c>
        /// (with interrupts masked and the FP controls at their defaults) and never returns. Returns the
        /// stack pointer to switch to.
        /// </summary>
        static abstract ulong PrepareStack(ulong stackTop);

        /// <summary>
        /// Saves the caller's callee-saved registers and FP controls on its stack, stores its stack pointer
        /// in <paramref name="saveStackPointer"/>, and resumes the thread whose stack pointer is
        /// <paramref name="next"/>. Returns when another switch resumes the caller. Called with interrupts masked.
        /// </summary>
        static abstract void Switch(ulong* saveStackPointer, ulong next);
    }
}
