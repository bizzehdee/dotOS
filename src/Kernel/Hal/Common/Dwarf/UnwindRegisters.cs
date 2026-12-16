using System.Runtime.InteropServices;

namespace DotKernel.Hal.Dwarf
{
    // A frame's registers, indexed by their DWARF numbers. The return-address column holds the pc.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct UnwindRegisters
    {
        public fixed ulong Values[CallFrameRow.RegisterCapacity];
    }
}
