namespace DotKernel.Hal.RiscV64
{
    // The RISC-V extensions the kernel looks for in the device tree.
    [System.Flags]
    internal enum RiscVExtension : ulong
    {
        None = 0,
        I = 1UL << 0,
        M = 1UL << 1,
        A = 1UL << 2,
        F = 1UL << 3,
        D = 1UL << 4,
        C = 1UL << 5,
        V = 1UL << 6,
        Zicsr = 1UL << 7,
        Zifencei = 1UL << 8,
        Zba = 1UL << 9,
        Zbb = 1UL << 10,
        Zbs = 1UL << 11,
        Zicond = 1UL << 12,
        Zicbom = 1UL << 13,
        Zkr = 1UL << 14,
        Sstc = 1UL << 15,
        Svpbmt = 1UL << 16,

        // G: IMAFD with Zicsr and Zifencei.
        G = I | M | A | F | D | Zicsr | Zifencei,

        // RV64GC: .NET 11's riscv64 baseline (plan §17.3), what ILC's "base" instruction set targets.
        Baseline = G | C,
    }
}
