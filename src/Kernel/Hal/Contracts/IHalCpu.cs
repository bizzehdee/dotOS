namespace DotKernel.Hal.Contracts
{
    /// <summary>The processor: what the kernel needs from the CPU it runs on (plan §3.1).</summary>
    internal interface IHalCpu
    {
        /// <summary>Stops this CPU for good, with interrupts masked. Never returns.</summary>
        static abstract void Halt();
    }
}
