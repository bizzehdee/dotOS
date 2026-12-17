namespace DotKernel.Core.Elf
{
    /// <summary>
    /// Where a thread's TLS block goes around its thread pointer (#30; ELF TLS, "ELF Handling For Thread-Local
    /// Storage", variants I and II). Pure: compiled into the kernel and into tests/Host.
    /// </summary>
    internal readonly struct TlsLayout
    {
        private TlsLayout(ulong blockBytes, ulong threadPointerOffset, ulong dataOffset, ulong blockAlign)
        {
            BlockBytes = blockBytes;
            ThreadPointerOffset = threadPointerOffset;
            DataOffset = dataOffset;
            BlockAlign = blockAlign;
        }

        /// <summary>The whole block: the TLS data and the thread control block.</summary>
        public ulong BlockBytes { get; }

        /// <summary>The thread pointer, from the block's start.</summary>
        public ulong ThreadPointerOffset { get; }

        /// <summary>Where the template's bytes go, from the block's start.</summary>
        public ulong DataOffset { get; }

        /// <summary>What the block's start must be aligned to.</summary>
        public ulong BlockAlign { get; }

        /// <summary>
        /// Variant I (<paramref name="above"/>: arm64, riscv64): the thread pointer at the block's start, the control
        /// block there, the data after it at the template's alignment. Variant II (x64): the data first, the thread
        /// pointer just after it at the template's alignment, the control block from there (it starts with its own
        /// address, which the loader writes).
        /// </summary>
        public static TlsLayout Compute(bool above, ulong controlBlockBytes, ulong memoryBytes, ulong align)
        {
            if (align < 16)
                align = 16;
            if (above)
            {
                var dataOffset = AlignUp(controlBlockBytes, align);
                return new TlsLayout(dataOffset + memoryBytes, 0, dataOffset, align);
            }

            var threadPointer = AlignUp(memoryBytes, align);
            return new TlsLayout(threadPointer + controlBlockBytes, threadPointer, 0, align);
        }

        private static ulong AlignUp(ulong value, ulong align) => (value + align - 1) & ~(align - 1);
    }
}
