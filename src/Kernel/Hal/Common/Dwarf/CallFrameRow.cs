using System.Runtime.InteropServices;

namespace DotKernel.Hal.Dwarf
{
    // One row of the call frame table: the CFA rule and a rule per register.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct CallFrameRow
    {
        // Enough for x64 (0-16) and arm64 (0-31 and 32 for the pc).
        public const int RegisterCapacity = 33;

        public ulong CfaRegister;
        public long CfaOffset;
        public fixed byte Rules[RegisterCapacity];

        // The offset or register number each rule uses.
        public fixed long Operands[RegisterCapacity];

        public RegisterRule GetRule(ulong register) => (RegisterRule)Rules[register];

        public long GetOperand(ulong register) => Operands[register];

        public void Set(ulong register, RegisterRule rule, long operand)
        {
            Rules[register] = (byte)rule;
            Operands[register] = operand;
        }
    }
}
