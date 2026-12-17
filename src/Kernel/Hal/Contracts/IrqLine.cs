namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// A device interrupt as the platform describes it: its number in the interrupt controller's space
    /// (a GSI on x64, an INTID on arm64, a source number on riscv64), how it is triggered and its polarity.
    /// </summary>
    internal readonly struct IrqLine
    {
        public IrqLine(uint number, IrqTrigger trigger, IrqPolarity polarity)
        {
            Number = number;
            Trigger = trigger;
            Polarity = polarity;
        }

        public uint Number { get; }

        public IrqTrigger Trigger { get; }

        public IrqPolarity Polarity { get; }
    }
}
