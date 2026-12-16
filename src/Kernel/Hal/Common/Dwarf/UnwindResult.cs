namespace DotKernel.Hal.Dwarf
{
    internal enum UnwindResult
    {
        // The registers now describe the calling frame.
        Stepped,

        // The return address is undefined: this was the outermost frame.
        Ended,

        // No FDE covers the pc.
        NoFrameInformation,

        // The CFA program or a memory read failed its checks; the registers are unchanged.
        Failed,
    }
}
