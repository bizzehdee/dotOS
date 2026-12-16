namespace DotKernel.Hal.Contracts
{
    /// <summary>Why a memory access faulted.</summary>
    internal enum FaultReason
    {
        /// <summary>No valid translation exists for the address.</summary>
        NotMapped,

        /// <summary>A translation exists but does not permit the access.</summary>
        Permission,

        /// <summary>Anything else the architecture reports (access flag, alignment, …).</summary>
        Other,
    }
}
