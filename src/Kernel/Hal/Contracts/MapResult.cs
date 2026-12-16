namespace DotKernel.Hal.Contracts
{
    // What IHalMmu.Map did. Anything but Mapped left the tables as they were.
    internal enum MapResult
    {
        Mapped,
        AlreadyMapped,
        Misaligned,
        SizeUnsupported,
        OutOfTableMemory,
        NotCanonical,
    }
}
