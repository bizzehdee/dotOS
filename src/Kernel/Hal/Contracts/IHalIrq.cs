namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// The interrupt controller (plan §3.1): finds it from the platform description, routes device
    /// interrupts to the boot CPU, and says which interrupt arrived, on every CPU.
    /// </summary>
    internal unsafe interface IHalIrq
    {
        /// <summary>
        /// Finds and sets up the controller with every device input masked. False when the platform
        /// describes none this HAL can drive; nothing else here may then be called.
        /// </summary>
        static abstract bool Initialise(PlatformAccess* platform);

        /// <summary>The controller, for the boot report (such as "x2APIC + IOAPIC" or "GICv3").</summary>
        static abstract string ControllerName { get; }

        /// <summary>How many device interrupt inputs the controller has.</summary>
        static abstract uint InputCount { get; }

        /// <summary>Anything else the boot report should say ("legacy PIC masked"), or "".</summary>
        static abstract string Notes { get; }

        /// <summary>
        /// Sets up another CPU's part of the controller as it starts (#24): what it needs to take its timer and
        /// IPIs. Device interrupts stay routed to the boot CPU.
        /// </summary>
        static abstract void InitialiseCpu();

        /// <summary>Routes <paramref name="line"/> to this CPU and unmasks it. False if the number is out of range.</summary>
        static abstract bool TryEnable(IrqLine line);

        /// <summary>Masks device interrupt <paramref name="number"/>.</summary>
        static abstract void Disable(uint number);

        /// <summary>
        /// Called from the trap path for a <see cref="TrapKind.Interrupt"/> trap: claims the interrupt
        /// from the controller and says what it is.
        /// </summary>
        static abstract InterruptSource Acknowledge(TrapFrame* frame);

        /// <summary>Signals end of interrupt for a <see cref="InterruptKind.Timer"/> or <see cref="InterruptKind.Device"/> source.</summary>
        static abstract void Complete(InterruptSource source);
    }
}
