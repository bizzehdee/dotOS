namespace DotKernel.Hal.Contracts
{
    /// <summary>Where a CPU stands with one speculative-execution weakness (#32, #113).</summary>
    internal enum SpeculationStatus
    {
        /// <summary>The CPU does not say; it may be exposed.</summary>
        NotReported,

        /// <summary>The CPU reports it is not affected, or has a hardware mitigation that needs nothing from the kernel.</summary>
        NotAffected,

        /// <summary>The kernel does something about it.</summary>
        Guarded,

        /// <summary>The CPU is affected, and the kernel does nothing about it.</summary>
        Affected,
    }

    /// <summary>
    /// What is done about Meltdown (rogue data cache load) and Spectre v2 (branch target injection) on this CPU, and from which
    /// register bit the kernel knows (#32, #113). It logs this at boot.
    /// </summary>
    internal readonly struct SpeculationReport
    {
        public SpeculationReport(SpeculationStatus meltdown, string meltdownSource, SpeculationStatus branchTarget, string branchTargetSource,
            string kernelGuard = null, string programGuard = null, string neighbourGuard = null)
        {
            Meltdown = meltdown;
            MeltdownSource = meltdownSource;
            BranchTarget = branchTarget;
            BranchTargetSource = branchTargetSource;
            KernelGuard = kernelGuard;
            ProgramGuard = programGuard;
            NeighbourGuard = neighbourGuard;
        }

        public SpeculationStatus Meltdown { get; }

        /// <summary>What the Meltdown answer comes from, such as "RDCL_NO" or "CSV3".</summary>
        public string MeltdownSource { get; }

        public SpeculationStatus BranchTarget { get; }

        /// <summary>Null when <see cref="BranchTarget"/> is <see cref="SpeculationStatus.Guarded"/>: the guards say it.</summary>
        public string BranchTargetSource { get; }

        /// <summary>What keeps programs from steering the kernel's branches, or null.</summary>
        public string KernelGuard { get; }

        /// <summary>What keeps one program from steering the next one's on the same CPU, or null.</summary>
        public string ProgramGuard { get; }

        /// <summary>What keeps hardware threads of one core from steering each other's, or null for nothing, or nothing to guard.</summary>
        public string NeighbourGuard { get; }
    }
}
