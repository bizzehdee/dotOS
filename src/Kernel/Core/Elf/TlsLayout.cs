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
        /// block there, the data after it at the template's alignment. Variant II (x64): the data ends exactly
        /// alignUp(memsz, align) below the thread pointer, which is where lld's local-exec offsets point (#117); the
        /// thread pointer is aligned to at least 16, and the control block runs from there (it starts with its own
        /// address, which the loader writes).
        /// </summary>
        public static TlsLayout Compute(bool above, ulong controlBlockBytes, ulong memoryBytes, ulong align)
        {
            if (align == 0)
                align = 1;
            var blockAlign = align < 16 ? 16 : align;
            if (above)
            {
                var dataOffset = AlignUp(controlBlockBytes, blockAlign);
                return new TlsLayout(dataOffset + memoryBytes, 0, dataOffset, blockAlign);
            }

            var threadPointer = AlignUp(memoryBytes, blockAlign);
            var data = threadPointer - AlignUp(memoryBytes, align);
            return new TlsLayout(threadPointer + controlBlockBytes, threadPointer, data, blockAlign);
        }

        private static ulong AlignUp(ulong value, ulong align) => (value + align - 1) & ~(align - 1);
    }
}
