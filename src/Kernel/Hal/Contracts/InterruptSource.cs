namespace DotKernel.Hal.Contracts
{
    /// <summary>What <see cref="IHalIrq.Acknowledge"/> found: the kind, and for a device its <see cref="IrqLine.Number"/>.</summary>
    internal readonly struct InterruptSource
    {
        public InterruptSource(InterruptKind kind, uint number)
        {
            Kind = kind;
            Number = number;
        }

        public InterruptKind Kind { get; }

        public uint Number { get; }
    }
}
