namespace DotKernel.Hal.Contracts
{
    /// <summary>Whether interrupts were enabled on this CPU before <c>SaveAndDisableInterrupts</c> masked them.</summary>
    internal readonly struct InterruptState
    {
        public InterruptState(bool wereEnabled) => WereEnabled = wereEnabled;

        public bool WereEnabled { get; }
    }
}
