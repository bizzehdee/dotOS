using DotKernel.Hal.Limine;

namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// Trap entry and the saved register frame (plan §3.1). Each architecture's trap stubs save the
    /// interrupted registers in a <see cref="TrapFrame"/> and call the kernel's <c>dk_trap_dispatch</c>.
    /// </summary>
    internal unsafe interface IHalTrap
    {
        /// <summary>
        /// Installs the architecture's trap tables so that every exception reaches the kernel, and keeps
        /// what backtraces need from <paramref name="layout"/>: the code and unwind-table bounds.
        /// riscv64 also keeps the direct-map offset from <paramref name="requests"/>, to read the page
        /// tables when it decodes a page fault. <paramref name="stackContaining"/> is the kernel's answer to
        /// which stack holds an address (boot, emergency or a thread's), so a walk reads only that stack.
        /// </summary>
        static abstract void Initialise(ImageLayout* layout, Requests* requests, delegate*<ulong, StackRange> stackContaining);

        /// <summary>How many stacks of its own each CPU's trap set-up needs (x64: IST1-3; others none).</summary>
        static abstract int TrapStacksPerCpu { get; }

        /// <summary>
        /// Installs the shared trap tables on another CPU as it starts (#24). <paramref name="trapStackTops"/>
        /// holds <see cref="TrapStacksPerCpu"/> stack tops the kernel allocated for this CPU.
        /// </summary>
        static abstract void InitialiseCpu(CpuLocal* local, ulong* trapStackTops);

        /// <summary>Whether the trap that saved <paramref name="frame"/> interrupted user mode.</summary>
        static abstract bool FromUser(TrapFrame* frame);

        /// <summary>Decodes the trap that saved <paramref name="frame"/>.</summary>
        static abstract TrapInfo Decode(TrapFrame* frame);

        /// <summary>
        /// Moves the saved program counter of a <see cref="TrapKind.Breakpoint"/> trap past the breakpoint
        /// instruction, so that returning from the trap carries on after it.
        /// </summary>
        static abstract void ResumePastBreakpoint(TrapFrame* frame);

        /// <summary>
        /// When the trap came from inside an access of <see cref="IHalCpu.ReadDevice"/> or <see cref="IHalCpu.WriteDevice"/>, makes
        /// the trap return to that access's caller (#63); what a read then gives means nothing. False for any other trap.
        /// </summary>
        static abstract bool TryLeaveDeviceAccess(TrapFrame* frame);

        /// <summary>
        /// A user thread's registers (#41), from the frame its last trap from user mode saved. <paramref name="threadPointer"/>
        /// is the thread's saved TLS register, for an architecture that keeps it outside the frame.
        /// </summary>
        static abstract void ReadUserRegisters(TrapFrame* frame, ulong threadPointer, DotOS.Abi.ThreadRegisters* state);

        /// <summary>
        /// Writes a user thread's registers into the frame it returns to user mode from (#41): every general register, pc and
        /// sp, and only the arithmetic flags; the privilege, interrupt and mode state stays the kernel's. The caller has
        /// checked the addresses (<c>UserRegisters.IsValid</c>). Returns the TLS register value for the thread to keep.
        /// </summary>
        static abstract ulong WriteUserRegisters(TrapFrame* frame, DotOS.Abi.ThreadRegisters* state);

        /// <summary>
        /// After a breakpoint instruction in user mode: the pc in <paramref name="frame"/> goes to the instruction itself, where the CPU put it
        /// after it (#195). "Resume" then tries it again, as for any other fault.
        /// </summary>
        static abstract void RestartBreakpoint(TrapFrame* frame);

        /// <summary>Whether the CPU can run one instruction of a program and then trap (#194); the next two are only called where it can.</summary>
        static abstract bool CanStep { get; }

        /// <summary>
        /// Just before this CPU returns to user mode through <paramref name="frame"/>, interrupts masked: it is to trap after one
        /// instruction. <paramref name="first"/> is false when an interrupt came between, and the instruction may have run already.
        /// </summary>
        static abstract void BeginStep(TrapFrame* frame, bool first);

        /// <summary>After any trap that came instead: this CPU steps no more, and with <paramref name="ended"/> nothing of it stays in the frame.</summary>
        static abstract void PauseStep(TrapFrame* frame, bool ended);

        /// <summary>How many registers <see cref="RegisterName"/> and <see cref="RegisterValue"/> report.</summary>
        static abstract int RegisterCount { get; }

        /// <summary>The architecture's name for register <paramref name="index"/>, in a fixed order.</summary>
        static abstract string RegisterName(int index);

        /// <summary>The value register <paramref name="index"/> held when the trap was taken.</summary>
        static abstract ulong RegisterValue(TrapFrame* frame, int index);

        /// <summary>
        /// Walks the stack that was interrupted by the trap that saved <paramref name="frame"/>, writing at
        /// most <paramref name="capacity"/> code addresses: first the trapping pc, then return addresses.
        /// Returns how many it wrote. Every stack read is checked, so a corrupt stack ends the walk early.
        /// </summary>
        static abstract int Backtrace(TrapFrame* frame, ulong* programCounters, int capacity);

        /// <summary>
        /// Walks the caller's own stack, as <see cref="Backtrace"/> does: every address written is a return
        /// address, starting with the one into the caller.
        /// </summary>
        static abstract int BacktraceFromHere(ulong* programCounters, int capacity);
    }
}
