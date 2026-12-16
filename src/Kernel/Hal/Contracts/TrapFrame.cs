namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// The registers a trap stub saved, seen from portable code only through a pointer: each
    /// architecture's <see cref="IHalTrap"/> knows the layout behind it.
    /// </summary>
    internal struct TrapFrame
    {
    }
}
