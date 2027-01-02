namespace DotKernel.Hal.Contracts
{
    /// <summary>What sort of trap this is, as far as portable code needs to know.</summary>
    internal enum TrapKind
    {
        /// <summary>An access to memory that the mappings did not allow (page fault, abort).</summary>
        MemoryFault,

        /// <summary>An undefined or reserved instruction.</summary>
        InvalidInstruction,

        /// <summary>An interrupt: from a device through the interrupt controller, or this CPU's timer.</summary>
        Interrupt,

        /// <summary>A breakpoint instruction (<c>int3</c>, <c>brk</c>, <c>ebreak</c>).</summary>
        Breakpoint,

        /// <summary>The CPU ran one instruction of a program and stopped, as it was told to (#194).</summary>
        Step,

        /// <summary>
        /// x64: a fault raised while the CPU delivered another. <see cref="TrapInfo.Address"/> is CR2, the
        /// page-fault address being delivered if a page fault is what failed: in a stack guard, that means
        /// the kernel stack overflowed and the page fault could not be pushed onto it.
        /// </summary>
        DoubleFault,

        /// <summary>A syscall from user mode (#28): x64 <c>syscall</c>, arm64 <c>svc</c>, riscv64 <c>ecall</c>.</summary>
        Syscall,

        /// <summary>Any other exception.</summary>
        Other,
    }
}
