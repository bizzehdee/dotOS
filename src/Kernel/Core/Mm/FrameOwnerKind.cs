namespace DotKernel.Core.Mm
{
    // The kinds of frame owner (plan P4). Free is 0, so a zeroed owner table means "all free".
    internal enum FrameOwnerKind : uint
    {
        Free = 0,
        Reserved = 1,
        Kernel = 2,
        Process = 3,
        Device = 4,
    }
}
