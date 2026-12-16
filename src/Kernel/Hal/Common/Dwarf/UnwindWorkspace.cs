using System.Runtime.InteropServices;

namespace DotKernel.Hal.Dwarf
{
    // Scratch space for one CFA program and one unwind step, supplied by the caller: the kernel keeps
    // it in static storage, since the panic may be reporting a corrupt or exhausted stack.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct UnwindWorkspace
    {
        // DW_CFA_remember_state nesting the kernel supports; deeper nesting fails the program.
        public const int StateStackDepth = 4;

        public CallFrameRow Current;

        // The row after the CIE's initial instructions, which DW_CFA_restore returns to.
        public CallFrameRow Initial;

        public CallFrameRow Saved0;
        public CallFrameRow Saved1;
        public CallFrameRow Saved2;
        public CallFrameRow Saved3;
        public int SavedCount;

        // The caller's registers, built here before they replace the current ones.
        public UnwindRegisters Next;
    }
}
