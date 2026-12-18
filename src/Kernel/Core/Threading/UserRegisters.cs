using DotKernel.Abi;

namespace DotKernel.Core.Threading
{
    /// <summary>
    /// The check every register state passes before it goes into a thread's frame (#41, <c>ThreadSetState</c>,
    /// <c>ExceptionReply</c>): its pc and TLS register lie in the user half and its sp at or below the user limit, so the
    /// return to user mode can never start in the kernel (on x64 a non-canonical pc would make it fault in ring 0). The flags
    /// are limited by each architecture's <c>WriteUserRegisters</c>. Pure: compiled into the kernel and into tests/Host.
    /// </summary>
    internal static unsafe class UserRegisters
    {
        public static bool IsValid(ThreadRegisters* state, ulong userLimit) =>
            state->ProgramCounter < userLimit && state->StackPointer <= userLimit && state->ThreadPointer < userLimit;
    }
}
