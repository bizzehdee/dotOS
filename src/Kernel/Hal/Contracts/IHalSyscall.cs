namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// Syscall entry and exit (plan §3.1, #28): each architecture's instruction (x64 <c>syscall</c>, arm64
    /// <c>svc #0</c>, riscv64 <c>ecall</c>) arrives as a trap that <see cref="IHalTrap.Decode"/> reports as
    /// <see cref="TrapKind.Syscall"/>, with the caller's registers in its trap frame. This maps them onto plan §7's
    /// portable number, six arguments and two results.
    /// </summary>
    internal unsafe interface IHalSyscall
    {
        /// <summary>Prepares this CPU's syscall entry (x64's STAR, LSTAR, SFMASK and EFER.SCE); a no-op elsewhere.</summary>
        static abstract void InitialiseCpu();

        /// <summary>The syscall number: <c>rax</c>, <c>x8</c> or <c>a7</c>.</summary>
        static abstract ulong Number(TrapFrame* frame);

        /// <summary>Argument <paramref name="index"/> (0–5): <c>rdi, rsi, rdx, r10, r8, r9</c>, <c>x0–x5</c> or <c>a0–a5</c>.</summary>
        static abstract ulong Argument(TrapFrame* frame, int index);

        /// <summary>The results: status in <c>rax</c>, <c>x0</c> or <c>a0</c>; value in <c>rdx</c>, <c>x1</c> or <c>a1</c>.</summary>
        static abstract void SetResult(TrapFrame* frame, ulong status, ulong value);

        /// <summary>
        /// Result register <paramref name="index"/> (0-6) of a call that returns a message (#35): status, value (the badge),
        /// then the info and 4 words. x64 <c>rax, rdx, rdi, rsi, r10, r8, r9</c>; arm64 <c>x0-x6</c>; riscv64 <c>a0-a6</c>.
        /// </summary>
        static abstract void SetReturn(TrapFrame* frame, int index, ulong value);

        /// <summary>Makes the return carry on after the syscall instruction (riscv64 moves sepc past <c>ecall</c>; elsewhere the saved pc already follows it).</summary>
        static abstract void ResumeAfterSyscall(TrapFrame* frame);
    }
}
