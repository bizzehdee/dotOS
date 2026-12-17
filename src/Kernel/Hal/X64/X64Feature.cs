namespace DotKernel.Hal.X64
{
    // The x64 features the kernel detects, as bits, in the order the boot report lists them.
    [System.Flags]
    internal enum X64Feature : ulong
    {
        None = 0,
        Sse3 = 1UL << 0,
        Ssse3 = 1UL << 1,
        Sse41 = 1UL << 2,
        Sse42 = 1UL << 3,
        Popcnt = 1UL << 4,
        Cmpxchg16b = 1UL << 5,
        LahfSahf = 1UL << 6,
        Xsave = 1UL << 7,
        Avx = 1UL << 8,
        Avx2 = 1UL << 9,
        NoExecute = 1UL << 10,
        WriteProtect = 1UL << 11,
        Smep = 1UL << 12,
        Smap = 1UL << 13,
        Rdrand = 1UL << 14,
        Rdseed = 1UL << 15,
        GlobalPages = 1UL << 16,
        Pcid = 1UL << 17,
        Invpcid = 1UL << 18,

        // x86-64-v2 as the psABI defines it; .NET 11's AOT baseline (plan §4).
        X86_64V2 = Sse3 | Ssse3 | Sse41 | Sse42 | Popcnt | Cmpxchg16b | LahfSahf,
    }
}
