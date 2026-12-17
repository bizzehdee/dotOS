using DotKernel.Hal.Limine;

namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// The machine's CPUs (plan §3.1): enumerating them, starting the ones Limine parked, and interrupting
    /// one with an IPI (#24). CPUs are numbered 0 to <see cref="CpuCount"/> − 1 in the boot loader's order.
    /// </summary>
    internal unsafe interface IHalSmp
    {
        /// <summary>The most CPUs the kernel takes; Limine may report more, and the rest stay parked.</summary>
        const int MaxCpus = 64;

        /// <summary>
        /// Copies what the kernel keeps from Limine's MP response, which lives in memory reclaimed later.
        /// With no response, the boot CPU is the only one. Called once, early, on the boot CPU.
        /// </summary>
        static abstract void Initialise(Requests* requests);

        static abstract int CpuCount { get; }

        /// <summary>How many CPUs Limine reported, which may exceed <see cref="CpuCount"/>.</summary>
        static abstract int ReportedCount { get; }

        static abstract int BootCpuIndex { get; }

        /// <summary>CPU <paramref name="index"/>'s LAPIC ID, MPIDR affinity fields or hart ID.</summary>
        static abstract ulong HardwareId(int index);

        /// <summary>
        /// Releases parked CPU <paramref name="index"/>: it runs <c>dk_ap_entry</c>, which turns FP/SIMD on and
        /// calls the kernel's <c>dk_ap_main(local)</c> on Limine's stack and page tables.
        /// </summary>
        static abstract void Start(int index, CpuLocal* local);

        /// <summary>Interrupts CPU <paramref name="index"/>; it sees an <see cref="InterruptKind.Ipi"/>. After the controller's per-CPU set-up.</summary>
        static abstract void SendIpi(int index);

        /// <summary>The IPI mechanism, for the boot report ("x2APIC ICR", "GICv3 SGI", "SBI IPI", "IMSIC").</summary>
        static abstract string IpiName { get; }
    }
}
