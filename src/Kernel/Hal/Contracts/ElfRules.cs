namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// What a user image must be on this architecture (#30): its <c>e_machine</c>, the <c>e_flags</c> bits it must have
    /// and may have, the <c>R_*_RELATIVE</c> relocation type, and its TLS ABI. Supplied by the HAL (IHalContext).
    /// </summary>
    internal readonly struct ElfRules
    {
        public ElfRules(ushort machine, uint requiredFlags, uint allowedFlags, uint relativeRelocation, bool tlsAboveThreadPointer, ulong tlsControlBlockBytes)
        {
            Machine = machine;
            RequiredFlags = requiredFlags;
            AllowedFlags = allowedFlags;
            RelativeRelocation = relativeRelocation;
            TlsAboveThreadPointer = tlsAboveThreadPointer;
            TlsControlBlockBytes = tlsControlBlockBytes;
        }

        public ushort Machine { get; }

        public uint RequiredFlags { get; }

        /// <summary>Every <c>e_flags</c> bit that may be set (the required ones included).</summary>
        public uint AllowedFlags { get; }

        public uint RelativeRelocation { get; }

        /// <summary>TLS variant I (arm64, riscv64): the block lies above the thread pointer; variant II (x64): below.</summary>
        public bool TlsAboveThreadPointer { get; }

        /// <summary>The thread control block: 16 bytes on arm64 and x64 (where it starts with its own address), 0 on riscv64.</summary>
        public ulong TlsControlBlockBytes { get; }
    }
}
