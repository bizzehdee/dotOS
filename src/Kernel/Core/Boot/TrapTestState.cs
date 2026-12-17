using System.Runtime.InteropServices;

namespace DotKernel.Core.Boot
{
    // What the trap scenario hands to dk_test_trap_roundtrip (Hal/<Arch>/TrapTest.S), which names these
    // offsets itself. The architecture fills the Out fields, the control values and the two counts; it
    // uses the first GprCount entries of the GPR arrays and the first FpBytes bytes of the FP arrays.
    [StructLayout(LayoutKind.Sequential, Size = 1560)]
    internal unsafe struct TrapTestState
    {
        public fixed ulong GprIn[32];       // 0
        public fixed ulong GprOut[32];      // 256
        public fixed byte FpIn[512];        // 512
        public fixed byte FpOut[512];       // 1024
        public ulong ControlIn;             // 1536
        public ulong ControlOut;            // 1544
        public uint GprCount;               // 1552
        public uint FpBytes;                // 1556
    }
}
