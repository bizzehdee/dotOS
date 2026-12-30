namespace DotKernel.Core.Smp
{
    /// <summary>What came of asking for a CPU to stop or start (#101).</summary>
    internal enum CpuChange
    {
        Done,
        AlreadySo,
        NoSuchCpu,

        /// <summary>The CPU that booted, or a machine whose firmware cannot start a CPU again.</summary>
        NotPossible,

        /// <summary>Another one is changing.</summary>
        Busy,

        /// <summary>It was started and did not come.</summary>
        Failed,
    }
}
