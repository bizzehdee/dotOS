namespace DotKernel.Hal.Contracts
{
    /// <summary>What sort of trap this is, as far as portable code needs to know.</summary>
    internal enum TrapKind
    {
        /// <summary>An access to memory that the mappings did not allow (page fault, abort).</summary>
        MemoryFault,

        /// <summary>An undefined or reserved instruction.</summary>
        InvalidInstruction,

        /// <summary>Any other exception.</summary>
        Other,
    }
}
