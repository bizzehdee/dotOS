namespace DotKernel.Hal.Dwarf
{
    // One FDE of .eh_frame with what its CIE says about it: the code it covers and the CFA programs.
    internal unsafe struct FrameDescription
    {
        public ulong PcBegin;
        public ulong PcEnd;
        public ulong CodeAlignment;
        public long DataAlignment;
        public ulong ReturnAddressRegister;
        public byte PointerEncoding;
        public bool IsSignalFrame;
        public byte* InitialInstructions;
        public byte* InitialInstructionsEnd;
        public byte* Instructions;
        public byte* InstructionsEnd;
    }
}
