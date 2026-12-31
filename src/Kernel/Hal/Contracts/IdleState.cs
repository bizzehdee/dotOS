namespace DotKernel.Hal.Contracts
{
    /// <summary>A way in which a CPU sleeps deeper than it does at any interrupt wait (#102), and still has its registers and its timer afterwards.</summary>
    internal readonly struct IdleState
    {
        public IdleState(uint argument, long worthwhile)
        {
            Argument = argument;
            WorthwhileNanoseconds = worthwhile;
        }

        /// <summary>What the architecture is told: MWAIT's hint, PSCI's power state, SBI's suspend type.</summary>
        public uint Argument { get; }

        /// <summary>How long it has to last to save anything, with the way in and out.</summary>
        public long WorthwhileNanoseconds { get; }
    }
}
