namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// A trap decoded by the architecture into portable terms (plan §3.1, <c>FaultInfo</c>). The memory
    /// fault members mean something only when <see cref="Kind"/> is <see cref="TrapKind.MemoryFault"/>;
    /// a <see cref="TrapKind.DoubleFault"/> carries an address too.
    /// </summary>
    internal readonly struct TrapInfo
    {
        public TrapInfo(TrapKind kind, string name, string codeName, ulong code, ulong programCounter)
        {
            Kind = kind;
            Name = name;
            CodeName = codeName;
            Code = code;
            ProgramCounter = programCounter;
        }

        /// <summary>A <see cref="TrapKind.MemoryFault"/>; <paramref name="address"/> is ignored unless <paramref name="hasAddress"/>.</summary>
        public TrapInfo(
            string name, string codeName, ulong code, ulong programCounter,
            MemoryAccess access, FaultReason reason, bool hasAddress, ulong address)
            : this(TrapKind.MemoryFault, name, codeName, code, programCounter)
        {
            Access = access;
            Reason = reason;
            HasAddress = hasAddress;
            Address = hasAddress ? address : 0;
        }

        /// <summary>A <see cref="TrapKind.DoubleFault"/>, with the last page-fault address.</summary>
        public static TrapInfo DoubleFault(string name, string codeName, ulong code, ulong programCounter, ulong lastFaultAddress) =>
            new(TrapKind.DoubleFault, name, codeName, code, programCounter, lastFaultAddress);

        private TrapInfo(TrapKind kind, string name, string codeName, ulong code, ulong programCounter, ulong address)
            : this(kind, name, codeName, code, programCounter)
        {
            HasAddress = true;
            Address = address;
        }

        public TrapKind Kind { get; }

        /// <summary>The architecture's name for the trap, such as "#PF page fault".</summary>
        public string Name { get; }

        /// <summary>What <see cref="Code"/> is, such as "vector" or "ESR".</summary>
        public string CodeName { get; }

        public ulong Code { get; }

        /// <summary>The address of the instruction that trapped.</summary>
        public ulong ProgramCounter { get; }

        public MemoryAccess Access { get; }

        public FaultReason Reason { get; }

        /// <summary>Whether the architecture reported the faulting address.</summary>
        public bool HasAddress { get; }

        public ulong Address { get; }
    }
}
