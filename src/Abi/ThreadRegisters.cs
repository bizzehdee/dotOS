using System.Runtime.InteropServices;

namespace DotKernel.Abi
{
    /// <summary>
    /// A user thread's register state (#41), as <c>ThreadGetState</c> and <c>ThreadSetState</c> copy it and an exception
    /// message carries it. Shared by the kernel and user images; the layout is fixed (tests/Host checks it). FP/SIMD state is
    /// not part of it.
    /// </summary>
    /// <remarks>
    /// <see cref="General"/> uses each architecture's own register numbering. x64: DWARF numbers 0-15 (rax, rdx, rcx, rbx,
    /// rsi, rdi, rbp; slot 7, rsp, unused; r8-r15). arm64: x0-x30. riscv64: x0-x31, where x0 is ignored and x2 mirrors
    /// <see cref="StackPointer"/>, which wins when they differ. <see cref="Flags"/> is RFLAGS on x64, the NZCV bits of PSTATE
    /// on arm64, and 0 on riscv64; only the arithmetic flags can be set. <see cref="ThreadPointer"/> is FS base,
    /// <c>TPIDR_EL0</c> or <c>tp</c>.
    /// </remarks>
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct ThreadRegisters
    {
        public const int GeneralCount = 32;

        /// <summary>Its size in words, as an exception message's buffer words carry it.</summary>
        public const int Words = GeneralCount + 4;

        public const int Size = Words * 8;

        public fixed ulong General[GeneralCount];
        public ulong ProgramCounter;
        public ulong StackPointer;
        public ulong Flags;
        public ulong ThreadPointer;
    }
}
