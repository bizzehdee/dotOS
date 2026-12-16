namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// Trap entry and the saved register frame (plan §3.1). Each architecture's trap stubs save the
    /// interrupted registers in a <see cref="TrapFrame"/> and call the kernel's <c>dk_trap_dispatch</c>.
    /// </summary>
    internal unsafe interface IHalTrap
    {
        /// <summary>Installs the architecture's trap tables so that every exception reaches the kernel.</summary>
        static abstract void Initialise();

        /// <summary>Decodes the trap that saved <paramref name="frame"/>.</summary>
        static abstract TrapInfo Decode(TrapFrame* frame);

        /// <summary>How many registers <see cref="RegisterName"/> and <see cref="RegisterValue"/> report.</summary>
        static abstract int RegisterCount { get; }

        /// <summary>The architecture's name for register <paramref name="index"/>, in a fixed order.</summary>
        static abstract string RegisterName(int index);

        /// <summary>The value register <paramref name="index"/> held when the trap was taken.</summary>
        static abstract ulong RegisterValue(TrapFrame* frame, int index);
    }
}
