namespace DotOS.Abi
{
    /// <summary>
    /// What the kernel sends to an exception port (#41) for a fault in user mode, and how the handler answers. Shared by the
    /// kernel and user images; values are permanent.
    /// </summary>
    /// <remarks>
    /// The message is a Call from the faulting thread with label <see cref="Label"/>: word 0 the <see cref="ExceptionKind"/>,
    /// word 1 the pc, word 2 the fault address (0 when the CPU gave none), word 3 the architecture's code (x64 vector, arm64
    /// ESR, riscv64 scause); then, in the receiver's IPC buffer, the <see cref="ThreadRegisters"/>. The answer is
    /// <c>ExceptionReply(action, state)</c>, or a plain Reply whose label is the action.
    /// </remarks>
    internal static class ExceptionMessage
    {
        /// <summary>The highest label (48 bits set): no protocol uses it for its own messages.</summary>
        public const ulong Label = 0xFFFF_FFFF_FFFF;

        public const int KindWord = 0;
        public const int ProgramCounterWord = 1;
        public const int AddressWord = 2;
        public const int CodeWord = 3;

        /// <summary>The register words that follow the 4 in registers.</summary>
        public const int Words = MessageInfo.RegisterWords + ThreadRegisters.Words;

        /// <summary>Resume the thread, with the state given (or as it was).</summary>
        public const ulong Resume = 1;

        /// <summary>Kill the thread's process, as if no port were bound.</summary>
        public const ulong Kill = 2;
    }

    /// <summary>The kind of fault an exception message reports (#41).</summary>
    internal enum ExceptionKind : ulong
    {
        MemoryFault = 1,
        InvalidInstruction = 2,
        Breakpoint = 3,
        Other = 4,

        /// <summary>No fault: the one instruction that <c>ThreadStep</c> asked for has run (#194). Without an answer the thread goes on.</summary>
        Step = 5,
    }
}
