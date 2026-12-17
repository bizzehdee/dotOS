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

        /// <summary>
        /// Enters user mode for the first time (#29), never returning: lays a user-mode trap frame at the top of
        /// the kernel stack that ends at <paramref name="kernelStackTop"/>, with every register zero but the
        /// pc, the stack pointer, the first argument register and (riscv64) <c>tp</c>, and leaves through the
        /// trap return. Interrupts are on in user mode; FP controls are at their defaults.
        /// </summary>
        static abstract void EnterUser(ulong kernelStackTop, ulong programCounter, ulong stackPointer, ulong argument, ulong threadPointer);

        /// <summary>
        /// The running user thread's TLS register as it left it (x64 FS base, arm64 <c>TPIDR_EL0</c>); riscv64's
        /// <c>tp</c> is in the thread's trap frame instead, so this returns <paramref name="saved"/> there.
        /// </summary>
        static abstract ulong SaveUserThreadPointer(ulong saved);

        /// <summary>Loads the next user thread's TLS register (a no-op on riscv64, see <see cref="SaveUserThreadPointer"/>).</summary>
        static abstract void RestoreUserThreadPointer(ulong value);

        /// <summary>
        /// Where traps from user mode put their frame on this CPU from now on: <paramref name="local"/>'s
        /// <c>KernelStackTop</c>, and on x64 the TSS's <c>rsp0</c> too.
        /// </summary>
        static abstract void SetKernelStackTop(CpuLocal* local, ulong top);

        /// <summary>
        /// What a user image must be on this architecture (#30): its ELF machine and flags, its RELATIVE relocation
        /// type and its TLS variant (psABIs: x86-64 62 and R_X86_64_RELATIVE 8, variant II; AArch64 183 and
        /// R_AARCH64_RELATIVE 1027, variant I with a 16-byte TCB; RISC-V 243 with the double-float ABI and
        /// R_RISCV_RELATIVE 3, variant I with no TCB).
        /// </summary>
        static abstract ElfRules ElfRules { get; }
    }
}
