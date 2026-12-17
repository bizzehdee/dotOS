namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// The page tables (plan §3.1): one format per architecture, the kernel's root, switching to it and
    /// local TLB invalidation. Roots are physical addresses of top-level tables. ASIDs arrive with user
    /// address spaces (M6).
    /// </summary>
    internal unsafe interface IHalMmu
    {
        /// <summary>
        /// Keeps where page tables get their frames, and reads what the format depends on (x64 1 GiB
        /// pages, the riscv64 mode). False when the boot loader left a paging mode this HAL does not handle.
        /// </summary>
        static abstract bool Initialise(PageTableMemory memory);

        /// <summary>The format, for the boot report: "x86-64 4-level", "Sv48", and so on.</summary>
        static abstract string FormatName { get; }

        /// <summary>The root the CPU translates kernel addresses through now.</summary>
        static abstract PhysAddr CurrentRoot { get; }

        static abstract bool SupportsPageSize(PageSize size);

        static abstract bool TryCreateRoot(out PhysAddr root);

        /// <summary>Maps one page; never replaces a mapping. The caller invalidates if it was cached before.</summary>
        static abstract MapResult Map(PhysAddr root, VirtAddr virtualAddress, PhysAddr physical, PageFlags flags, PageSize size);

        /// <summary>Removes one page, freeing tables left empty. The caller invalidates the address.</summary>
        static abstract UnmapResult Unmap(PhysAddr root, VirtAddr virtualAddress, PageSize size);

        static abstract bool Translate(PhysAddr root, VirtAddr virtualAddress, out PhysAddr physical, out PageFlags flags, out PageSize size);

        /// <summary>Makes <paramref name="root"/> the kernel's root and drops every TLB entry of this CPU, global ones included.</summary>
        static abstract void Activate(PhysAddr root);

        /// <summary>Drops this CPU's TLB entries for one page.</summary>
        static abstract void InvalidateLocal(VirtAddr virtualAddress);

        /// <summary>
        /// Gives another CPU, as it starts (#24), the MMU set-up the boot CPU's <see cref="Initialise"/> made:
        /// x64's PAT, arm64's MAIR and the TTBR0 that maps the UART. Before <see cref="Activate"/> on that CPU.
        /// </summary>
        static abstract void InitialiseCpu();

        /// <summary>
        /// Whether <see cref="InvalidateEverywhere"/> reaches every CPU by itself (arm64's broadcast TLBI). Where
        /// it does not (x64, riscv64), the kernel asks each CPU to invalidate locally with an IPI.
        /// </summary>
        static abstract bool InvalidatesEverywhere { get; }

        /// <summary>Drops every CPU's TLB entries for one page, waiting until all have. Only where <see cref="InvalidatesEverywhere"/>.</summary>
        static abstract void InvalidateEverywhere(VirtAddr virtualAddress);
    }
}
