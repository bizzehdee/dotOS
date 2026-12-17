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

        /// <summary>Any other exception.</summary>
        Other,
    }
}
