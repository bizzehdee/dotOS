namespace DotKernel.Hal.X64
{
    /// <summary>How the kernel's indirect branches are kept from what programs taught the predictors (#113).</summary>
    internal enum BranchGuard
    {
        /// <summary>The CPU offers nothing.</summary>
        None,

        /// <summary>IBRS, which has to be written again on each entry from user mode.</summary>
        IbrsOnEntry,

        /// <summary>IBRS that stays on: Intel's enhanced IBRS, or an AMD CPU that says it is meant to.</summary>
        Ibrs,

        /// <summary>AMD's Automatic IBRS: a bit of EFER, and the CPU does the rest.</summary>
        AutomaticIbrs,
    }

    /// <summary>What CPUID and the MSRs say that matters here.</summary>
    internal struct X64SpeculationFacts
    {
        public bool IsIntel;
        public bool IsAmd;
        public uint Leaf7Edx;                   // CPUID 7, sub-leaf 0
        public uint Leaf7Sub2Edx;               // CPUID 7, sub-leaf 2
        public ulong ArchCapabilities;          // IA32_ARCH_CAPABILITIES, 0 without it
        public uint ExtendedLeaf8Ebx;           // CPUID 8000_0008
        public uint ExtendedLeaf21Eax;          // CPUID 8000_0021
        public bool HasThreads;                 // more than one hardware thread on a core
    }

    /// <summary>
    /// Which protections from speculative execution a CPU needs and can have (#113). Intel SDM vol. 4, table 2-2 (IA32_SPEC_CTRL,
    /// IA32_PRED_CMD, IA32_ARCH_CAPABILITIES); AMD 111006, "Indirect Branch Control Extension"; AMD APM vol. 3, CPUID Fn8000_0008 and
    /// Fn8000_0021. Pure: compiled into the kernel and into tests/Host.
    /// </summary>
    internal readonly struct X64Speculation
    {
        private const uint HasIbrsAndBarrier = 1u << 26;        // leaf 7, EDX
        private const uint HasNeighbourGuard = 1u << 27;
        private const uint HasHistoryGuard = 1u << 4;           // leaf 7 sub-leaf 2, EDX: BHI_CTRL
        private const ulong MeltdownFree = 1UL << 0;            // IA32_ARCH_CAPABILITIES: RDCL_NO
        private const ulong IbrsStaysOn = 1UL << 1;             // IBRS_ALL
        private const uint AmdHasBarrier = 1u << 12;            // 8000_0008, EBX
        private const uint AmdHasIbrs = 1u << 14;
        private const uint AmdHasNeighbourGuard = 1u << 15;
        private const uint AmdIbrsStaysOn = 1u << 16;
        private const uint AmdAutomaticIbrs = 1u << 8;          // 8000_0021, EAX

        // IA32_SPEC_CTRL.
        public const uint ControlIbrs = 1u << 0;
        public const uint ControlStibp = 1u << 1;
        public const uint ControlHistory = 1u << 10;            // BHI_DIS_S

        private X64Speculation(bool isolates, BranchGuard guard, bool hasBarrier, bool guardsNeighbours, uint control)
        {
            IsolatesPrograms = isolates;
            Guard = guard;
            HasBarrier = hasBarrier;
            GuardsNeighbours = guardsNeighbours;
            Control = control;
        }

        /// <summary>Programs run on page tables without the kernel, because of Meltdown.</summary>
        public bool IsolatesPrograms { get; }

        public BranchGuard Guard { get; }

        /// <summary>IBPB: a branch after it takes nothing from one before it.</summary>
        public bool HasBarrier { get; }

        /// <summary>STIBP: the other hardware threads of a core do not steer this one's branches.</summary>
        public bool GuardsNeighbours { get; }

        /// <summary>What IA32_SPEC_CTRL holds from now on; 0 when it is to be left alone, and may not exist.</summary>
        public uint Control { get; }

        public static X64Speculation Choose(in X64SpeculationFacts facts)
        {
            // AMD says that its CPUs are not affected. Whoever says nothing may be.
            var isolates = !facts.IsAmd && (facts.ArchCapabilities & MeltdownFree) == 0;

            var hasIbrs = (facts.Leaf7Edx & HasIbrsAndBarrier) != 0 || (facts.ExtendedLeaf8Ebx & AmdHasIbrs) != 0;
            var staysOn = (facts.ArchCapabilities & IbrsStaysOn) != 0 || (facts.ExtendedLeaf8Ebx & AmdIbrsStaysOn) != 0;
            var guard = facts.IsAmd && (facts.ExtendedLeaf21Eax & AmdAutomaticIbrs) != 0 ? BranchGuard.AutomaticIbrs
                : !hasIbrs ? BranchGuard.None
                : staysOn ? BranchGuard.Ibrs
                : BranchGuard.IbrsOnEntry;

            var control = guard is BranchGuard.Ibrs or BranchGuard.IbrsOnEntry ? ControlIbrs : 0;
            var guardsNeighbours = facts.HasThreads
                && ((facts.Leaf7Edx & HasNeighbourGuard) != 0 || (facts.ExtendedLeaf8Ebx & AmdHasNeighbourGuard) != 0);
            if (guardsNeighbours)
                control |= ControlStibp;
            if (facts.IsIntel && (facts.Leaf7Sub2Edx & HasHistoryGuard) != 0)
                control |= ControlHistory;

            var hasBarrier = (facts.Leaf7Edx & HasIbrsAndBarrier) != 0 || (facts.ExtendedLeaf8Ebx & AmdHasBarrier) != 0;
            return new X64Speculation(isolates, guard, hasBarrier, guardsNeighbours, control);
        }
    }
}
