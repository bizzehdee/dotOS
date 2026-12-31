namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// One IOMMU (#73, plan P1), as <c>DmaDomain</c> uses it: page tables in its own format, and which of them a device goes through. Devices
    /// are named by PCI requester id (bus, device, function). Not thread-safe: the caller holds one lock around it.
    /// </summary>
    internal unsafe interface IIommu
    {
        /// <summary>For the log, such as "RISC-V IOMMU".</summary>
        string Name { get; }

        /// <summary>Domains have the numbers 1 to this, both included.</summary>
        uint LastDomain { get; }

        /// <summary>Whether a device's MSIs go through its page tables as its other writes do, so that their addresses must be open.</summary>
        bool TranslatesMsis { get; }

        bool Covers(uint requesterId);

        bool TryCreateTables(in PageTableMemory memory, out PhysAddr root);

        /// <summary>Opens the 4 KiB at <paramref name="page"/>, under its own address, to read and write.</summary>
        /// <param name="isRegisters">It is not memory: where MSIs are written to.</param>
        MapResult Map(in PageTableMemory memory, PhysAddr root, PhysAddr page, bool isRegisters);

        /// <summary>Closes it; it may still be reached until <see cref="TryFlush"/>.</summary>
        void Unmap(in PageTableMemory memory, PhysAddr root, PhysAddr page);

        /// <summary>Frees every table, the root too.</summary>
        void DestroyTables(in PageTableMemory memory, PhysAddr root);

        /// <summary>Whether opened pages can be used only after <see cref="TryFlush"/>.</summary>
        bool OpeningNeedsFlush { get; }

        /// <summary>From now on the device reaches what the tables open. False when there is no memory for it, or no answer.</summary>
        bool TryAttach(uint requesterId, PhysAddr root, uint domain);

        /// <summary>From the next <see cref="TryFlush"/> on the device reaches nothing.</summary>
        void Detach(uint requesterId);

        /// <summary>
        /// Drops everything kept of a domain. With true, what was closed cannot be reached any more, what devices had read or written there
        /// is over, and no freed table is read. False when it does not answer.
        /// </summary>
        bool TryFlush(uint domain);

        /// <summary>The interrupt that says that there are faults; false when it has none that can be used.</summary>
        bool TryGetFaultLine(out IrqLine line);

        /// <summary>From now on that interrupt comes; not before, so that its handler is there.</summary>
        void ReportFaults();

        /// <summary>The next access that was refused; false when there is no more.</summary>
        bool TryTakeFault(out IommuFault fault);

        /// <summary>
        /// The machine slept (#109), and the IOMMU has forgotten where its tables are: turns it on again with those that there are, and has it report faults
        /// if it did. False when it does not start, or on machines that do not sleep.
        /// </summary>
        bool TryRestore();
    }

    /// <summary>An access that an IOMMU refused.</summary>
    internal readonly struct IommuFault
    {
        public IommuFault(uint requesterId, ulong address, bool isWrite, uint cause)
        {
            RequesterId = requesterId;
            HasAddress = true;
            HasDirection = true;
            Address = address;
            IsWrite = isWrite;
            Cause = cause;
        }

        /// <summary>One that may have been reading or writing.</summary>
        public IommuFault(uint requesterId, ulong address, uint cause)
        {
            RequesterId = requesterId;
            HasAddress = true;
            HasDirection = false;
            Address = address;
            IsWrite = false;
            Cause = cause;
        }

        /// <summary>Of a device that nothing is known of but this.</summary>
        public IommuFault(uint requesterId, uint cause)
        {
            RequesterId = requesterId;
            HasAddress = false;
            HasDirection = false;
            Address = 0;
            IsWrite = false;
            Cause = cause;
        }

        public uint RequesterId { get; }

        /// <summary>Whether <see cref="Address"/> says anything.</summary>
        public bool HasAddress { get; }

        /// <summary>Whether <see cref="IsWrite"/> does.</summary>
        public bool HasDirection { get; }

        public ulong Address { get; }

        public bool IsWrite { get; }

        /// <summary>The IOMMU's own code for why.</summary>
        public uint Cause { get; }

        /// <summary>The same device at the same page for the same reason.</summary>
        public bool IsLike(in IommuFault other) =>
            RequesterId == other.RequesterId && HasAddress == other.HasAddress && HasDirection == other.HasDirection && Address >> 12 == other.Address >> 12 && IsWrite == other.IsWrite && Cause == other.Cause;
    }
}
