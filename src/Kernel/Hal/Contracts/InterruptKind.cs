namespace DotKernel.Hal.Contracts
{
    internal enum InterruptKind
    {
        /// <summary>This CPU's one-shot timer (<see cref="IHalTimer"/>) expired.</summary>
        Timer,

        /// <summary>A device interrupt routed through the interrupt controller.</summary>
        Device,

        /// <summary>Another CPU sent this one an IPI (<see cref="IHalSmp.SendIpi"/>).</summary>
        Ipi,

        /// <summary>The controller had nothing to deliver after all; nothing to complete.</summary>
        Spurious,
    }
}
