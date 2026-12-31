namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// The page tables (plan §3.1): one format per architecture, the kernel's root, user roots (#29),
    /// switching between them with address-space identifiers (ASIDs: x64 PCIDs, arm64 ASIDs, riscv64 satp
    /// ASIDs), and TLB invalidation. Roots are physical addresses of top-level tables. User addresses are the
    /// lower half, <c>[0, UserLimit)</c>; the kernel's are the upper half.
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

        /// <summary>The first address above the user half: 2^47 on x64 and Sv48, 2^48 on arm64, 2^38 on Sv39.</summary>
        static abstract ulong UserLimit { get; }

        /// <summary>
        /// How many entries at the start of a user root map user addresses: 256 where user and kernel share one
        /// root (x64, riscv64), 512 where the user root is a table of its own (arm64 TTBR0).
        /// </summary>
        static abstract int UserRootEntries { get; }

        /// <summary>
        /// Before any user root exists: where the kernel shares its root with user roots (x64, riscv64), creates
        /// every top-level table of the kernel half, so the entries each user root copies never change.
        /// </summary>
        static abstract bool PrepareKernelRoot(PhysAddr kernelRoot);

        /// <summary>A new user root: empty user half; on x64 and riscv64 a copy of the kernel's top-level entries.</summary>
        static abstract bool TryCreateUserRoot(PhysAddr kernelRoot, out PhysAddr root);

        /// <summary>How many frames in a row a user root takes: 2 where programs run on one of their own beside it (#113).</summary>
        static abstract int UserRootFrames { get; }

        /// <summary>
        /// The root that programs run on in the address space of <paramref name="root"/>, with next to nothing of the kernel in it
        /// (#113, on CPUs that Meltdown affects); false when they run on <paramref name="root"/> itself.
        /// </summary>
        static abstract bool TryGetProgramRoot(PhysAddr root, out PhysAddr program);

        /// <summary>
        /// Takes apart a user root's user half: calls <paramref name="freeLeaf"/> with each mapped frame's physical
        /// address and size, and frees every table below the root (not the root itself, nor the shared kernel half).
        /// </summary>
        static abstract void DestroyUserHalf(PhysAddr root, delegate*<ulong, ulong, void> freeLeaf);

        /// <summary>How many ASIDs the CPU tags TLB entries with, 0 included; 1 means none (every switch flushes).</summary>
        static abstract int AsidCount { get; }

        /// <summary>
        /// Translates user addresses through <paramref name="root"/>, tagged with <paramref name="asid"/>. With
        /// <paramref name="flush"/>, first drops this CPU's non-global entries for that ASID.
        /// </summary>
        static abstract void ActivateUser(PhysAddr root, int asid, bool flush);

        /// <summary>Leaves no user address space active on this CPU: the kernel's root alone, or an empty user root (arm64).</summary>
        static abstract void ActivateKernelOnly();

        /// <summary>Drops this CPU's non-global TLB entries tagged <paramref name="asid"/>.</summary>
        static abstract void InvalidateAsidLocal(int asid);

        /// <summary>Drops every CPU's non-global entries tagged <paramref name="asid"/>. Only where <see cref="InvalidatesEverywhere"/>.</summary>
        static abstract void InvalidateAsidEverywhere(int asid);

        /// <summary>
        /// The first step of making code written at kernel address <paramref name="address"/> runnable (#116): its bytes reach
        /// where instruction fetch reads them. <see cref="SynchroniseInstructions"/> follows.
        /// </summary>
        static abstract void CleanInstructions(ulong address, ulong bytes);

        /// <summary>
        /// The second step: drops instructions fetched before <see cref="CleanInstructions"/>, on every CPU where
        /// <see cref="SynchronisesInstructionsEverywhere"/>, on this one alone otherwise.
        /// </summary>
        static abstract void SynchroniseInstructions();

        /// <summary>
        /// Whether one CPU synchronises them all (x64, whose fetch is coherent, and arm64, which broadcasts). Where it does
        /// not (riscv64's <c>fence.i</c>), the kernel asks each CPU with an IPI.
        /// </summary>
        static abstract bool SynchronisesInstructionsEverywhere { get; }
    }
}
