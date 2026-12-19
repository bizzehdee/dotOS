namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// What a user image must be on this architecture (#30): its <c>e_machine</c>, the <c>e_flags</c> bits it must have
    /// and may have, the <c>R_*_RELATIVE</c> relocation type, and its TLS ABI. Supplied by the HAL (IHalContext), and by
    /// <see cref="TryForMachine"/> to the user runtime's loader (#48), which knows its machine from its own ELF header.
    /// Pure: compiled into the kernel, the user runtime and tests/Host.
    /// </summary>
    internal readonly struct ElfRules
    {
        // e_machine (ELF gABI): EM_X86_64, EM_AARCH64, EM_RISCV.
        public const ushort MachineX64 = 62;
        public const ushort MachineArm64 = 183;
        public const ushort MachineRiscV64 = 243;

        // R_X86_64_RELATIVE, R_AARCH64_RELATIVE, R_RISCV_RELATIVE (each psABI's relocation table).
        private const uint X64Relative = 8;
        private const uint Arm64Relative = 1027;
        private const uint RiscV64Relative = 3;

        // e_flags (RISC-V ELF psABI, "File Header"): EF_RISCV_FLOAT_ABI_DOUBLE, and EF_RISCV_RVC, which may be set.
        private const uint DoubleFloatAbi = 0x4;
        private const uint CompressedInstructions = 0x1;

        private const ulong ControlBlockBytes = 16;

        public static ElfRules X64 => new(MachineX64, 0, 0, X64Relative, false, ControlBlockBytes);

        public static ElfRules Arm64 => new(MachineArm64, 0, 0, Arm64Relative, true, ControlBlockBytes);

        public static ElfRules RiscV64 => new(MachineRiscV64, DoubleFloatAbi, DoubleFloatAbi | CompressedInstructions, RiscV64Relative, true, 0);

        /// <summary>The rules for <paramref name="machine"/>; false for a machine DotKernel does not run on.</summary>
        public static bool TryForMachine(ushort machine, out ElfRules rules)
        {
            rules = machine switch
            {
                MachineX64 => X64,
                MachineArm64 => Arm64,
                MachineRiscV64 => RiscV64,
                _ => default,
            };
            return rules.Machine != 0;
        }

        public ElfRules(ushort machine, uint requiredFlags, uint allowedFlags, uint relativeRelocation, bool tlsAboveThreadPointer, ulong tlsControlBlockBytes)
        {
            Machine = machine;
            RequiredFlags = requiredFlags;
            AllowedFlags = allowedFlags;
            RelativeRelocation = relativeRelocation;
            TlsAboveThreadPointer = tlsAboveThreadPointer;
            TlsControlBlockBytes = tlsControlBlockBytes;
        }

        public ushort Machine { get; }

        public uint RequiredFlags { get; }

        /// <summary>Every <c>e_flags</c> bit that may be set (the required ones included).</summary>
        public uint AllowedFlags { get; }

        public uint RelativeRelocation { get; }

        /// <summary>TLS variant I (arm64, riscv64): the block lies above the thread pointer; variant II (x64): below.</summary>
        public bool TlsAboveThreadPointer { get; }

        /// <summary>The thread control block: 16 bytes on arm64 and x64 (where it starts with its own address), 0 on riscv64.</summary>
        public ulong TlsControlBlockBytes { get; }
    }
}
