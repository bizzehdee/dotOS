namespace DotKernel.Core.Sched
{
    /// <summary>The three scheduling classes (plan §2): real-time before fair before idle.</summary>
    internal enum SchedClass : byte
    {
        /// <summary>Fixed priority with a budget per period; only kernel code grants it until M7.</summary>
        RealTime,

        /// <summary>EEVDF, almost everything.</summary>
        Fair,

        /// <summary>Runs only when a CPU has nothing else to do.</summary>
        Idle,
    }
}
