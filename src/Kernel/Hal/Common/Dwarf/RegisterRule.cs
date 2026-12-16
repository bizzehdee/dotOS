namespace DotKernel.Hal.Dwarf
{
    // How to recover a register of the calling frame (DWARF 5, 6.4.1). SameValue is the default: a
    // register the CFA program never mentions keeps its value.
    internal enum RegisterRule : byte
    {
        SameValue = 0,
        Undefined,

        // Saved at CFA + offset.
        Offset,

        // The value is CFA + offset itself.
        ValueOffset,

        // Held in another register.
        Register,
    }
}
