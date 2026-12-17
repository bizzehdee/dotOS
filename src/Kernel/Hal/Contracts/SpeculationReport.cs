namespace DotKernel.Hal.Contracts
{
    /// <summary>What a CPU says about one speculative-execution weakness (#32).</summary>
    internal enum SpeculationStatus
    {
        /// <summary>The CPU does not say; it may be exposed.</summary>
        NotReported,

        /// <summary>The CPU reports it is not affected, or has a hardware mitigation that needs nothing from the kernel.</summary>
        NotAffected,

        /// <summary>The CPU reports a hardware mitigation the kernel must still turn on (#113).</summary>
        MitigationAvailable,

        /// <summary>The CPU is affected and the kernel does not mitigate it yet (#113).</summary>
        Affected,
    }

    /// <summary>
    /// What this CPU reports about Meltdown (rogue data cache load) and Spectre v2 (branch target injection), and from
    /// which register bit (#32). The kernel logs it at boot; KPTI and Spectre v2 controls are #113.
    /// </summary>
    internal readonly struct SpeculationReport
    {
        public SpeculationReport(SpeculationStatus meltdown, string meltdownSource, SpeculationStatus branchTarget, string branchTargetSource)
        {
            Meltdown = meltdown;
            MeltdownSource = meltdownSource;
            BranchTarget = branchTarget;
            BranchTargetSource = branchTargetSource;
        }

        public SpeculationStatus Meltdown { get; }

        /// <summary>What the Meltdown answer comes from, such as "RDCL_NO" or "CSV3".</summary>
        public string MeltdownSource { get; }

        public SpeculationStatus BranchTarget { get; }

        public string BranchTargetSource { get; }
    }
}
