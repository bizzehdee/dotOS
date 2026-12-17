namespace DotKernel.Hal.Contracts
{
    /// <summary>A core's class on a hybrid CPU (plan §2, "Topology-aware"): which work it suits.</summary>
    internal enum CoreClass : byte
    {
        /// <summary>Not hybrid, or the platform does not say.</summary>
        Unknown,

        /// <summary>A performance core (Intel P-core, Arm big core, AMD performance core).</summary>
        Performance,

        /// <summary>An efficiency core (Intel E-core, Arm LITTLE core, AMD efficiency core).</summary>
        Efficiency,
    }
}
