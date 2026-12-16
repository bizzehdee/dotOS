namespace DotKernel.Hal.Arm64
{
    // The arm64 features the kernel detects, as bits, in the order the boot report lists them.
    [System.Flags]
    internal enum Arm64Feature : ulong
    {
        None = 0,
        FloatingPoint = 1UL << 0,
        AdvancedSimd = 1UL << 1,
        Crc32 = 1UL << 2,
        Aes = 1UL << 3,
        Sha1 = 1UL << 4,
        Sha2 = 1UL << 5,
        LargeSystemExtensions = 1UL << 6,
        RandomNumber = 1UL << 7,
        PointerAuthentication = 1UL << 8,
        BranchTargetIdentification = 1UL << 9,
        PrivilegedAccessNever = 1UL << 10,
        WriteImpliesExecuteNever = 1UL << 11,

        // ARMv8.0-A with FP and AdvSIMD: .NET 11's arm64 baseline (plan §4).
        Baseline = FloatingPoint | AdvancedSimd,
    }
}
