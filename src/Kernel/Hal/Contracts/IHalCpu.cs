using System;
using DotKernel.Hal.Limine;
using DotOS.Abi;

namespace DotKernel.Hal.Contracts
{
    /// <summary>The processor: what the kernel needs from the CPU it runs on (plan §3.1).</summary>
    internal unsafe interface IHalCpu
    {
        /// <summary>
        /// Reads the CPU's identification registers. Called once, early, before any other member here
        /// except <see cref="Halt"/>; it must use no instruction above the architecture's baseline.
        /// <paramref name="requests"/> carries what the boot loader knows: riscv64 reads its ISA from
        /// the device tree, because S-mode cannot read misa.
        /// </summary>
        static abstract void Detect(Requests* requests);

        /// <summary>The vendor and identification value read by <see cref="Detect"/>.</summary>
        static abstract CpuIdentity Identity { get; }

        /// <summary>The instruction baseline the kernel is compiled for, for messages.</summary>
        static abstract string BaselineName { get; }

        /// <summary>Whether this CPU has every feature of <see cref="BaselineName"/>.</summary>
        static abstract bool MeetsBaseline { get; }

        /// <summary>
        /// Turns on the FP/SIMD state and the protections this CPU supports (plan P1). Called on the boot CPU
        /// after the baseline check has passed, and on every other CPU as it starts (#24), before it switches
        /// to the kernel's page tables (x64 needs EFER.NXE for them).
        /// </summary>
        static abstract void EnableFeatures();

        /// <summary>How many features <see cref="GetFeature"/> reports.</summary>
        static abstract int FeatureCount { get; }

        /// <summary>The feature at <paramref name="index"/> (0 to <see cref="FeatureCount"/> − 1), in a fixed order.</summary>
        static abstract CpuFeature GetFeature(int index);

        /// <summary>
        /// Reads 64 bits from the CPU's hardware random number generator (RDSEED or RDRAND on x64,
        /// <c>RNDR</c> on arm64, the Zkr <c>seed</c> CSR on riscv64). False when the CPU has none, or it
        /// delivered nothing within a bounded number of retries. <paramref name="source"/> names the
        /// instruction used, for the boot report. Called after <see cref="Detect"/>.
        /// </summary>
        static abstract bool TryReadHardwareRandom(out ulong value, out string source);

        /// <summary>
        /// A free-running counter that advances at least once per microsecond (the TSC, <c>CNTVCT_EL0</c>,
        /// the <c>time</c> CSR), for timing jitter when no better entropy exists.
        /// </summary>
        static abstract ulong ReadCycleCounter();

        /// <summary>
        /// Executes an instruction the architecture defines as permanently undefined (x64 <c>ud2</c>,
        /// arm64 <c>udf #0</c>), so the CPU takes an invalid-instruction trap at once.
        /// </summary>
        static abstract void RaiseInvalidInstruction();

        /// <summary>Lets this CPU take interrupts.</summary>
        static abstract void EnableInterrupts();

        /// <summary>Masks interrupts on this CPU.</summary>
        static abstract void DisableInterrupts();

        /// <summary>Masks interrupts on this CPU and says whether they were enabled, for <see cref="RestoreInterrupts"/>.</summary>
        static abstract InterruptState SaveAndDisableInterrupts();

        /// <summary>Enables interrupts again if <paramref name="state"/> says they were enabled; otherwise leaves them masked.</summary>
        static abstract void RestoreInterrupts(InterruptState state);

        /// <summary>Whether this CPU takes interrupts now.</summary>
        static abstract bool InterruptsEnabled { get; }

        /// <summary>
        /// Reads <paramref name="location"/> with acquire ordering: no later load or store of this CPU is
        /// performed before it. <c>Volatile.Read</c> gives that on x64 and arm64 but not on riscv64, where
        /// .NET 11's JIT fences before the load instead of after it (wiki page Threads-and-processors).
        /// </summary>
        static abstract int LoadAcquire(ref int location);

        /// <inheritdoc cref="LoadAcquire(ref int)"/>
        static abstract long LoadAcquire(ref long location);

        /// <summary>Tells the CPU it is in a spin-wait loop (x64 <c>pause</c>, arm64 <c>yield</c>, riscv64 <c>pause</c>).</summary>
        static abstract void SpinWaitHint();

        /// <summary>
        /// Called with interrupts masked: sleeps until an interrupt is pending, lets it be taken, and
        /// returns with interrupts masked again. An interrupt that arrives between the caller's last check
        /// and the sleep is not lost: it ends the sleep.
        /// </summary>
        static abstract void WaitForInterrupt();

        /// <summary>As above, in one of <see cref="FindIdleStates"/> (#102). A CPU that refuses the state waits as above.</summary>
        static abstract void WaitForInterrupt(IdleState state);

        /// <summary>
        /// The deeper ways to wait that this CPU has and that save power here, from shallow to deep, and how many were written. Once, on the boot CPU,
        /// whose states are taken for every CPU's.
        /// </summary>
        /// <param name="isForced">For tests: also ones that work and save nothing, as in an emulator.</param>
        static abstract int FindIdleStates(PlatformAccess* platform, bool isForced, Span<IdleState> states);

        /// <summary>What <see cref="WaitForInterrupt()"/> uses, for the boot report.</summary>
        static abstract string PlainWaitName { get; }

        /// <summary>What <see cref="WaitForInterrupt(IdleState)"/> uses.</summary>
        static abstract string DeepWaitName { get; }

        /// <summary>
        /// Tells this CPU what to prefer when it picks its speed (#102), and has it pick, where it can. Interrupts masked. A no-op elsewhere. After
        /// <see cref="Detect"/>.
        /// </summary>
        static abstract void ApplyPowerProfile(PowerProfile profile);

        /// <summary>What picks the CPUs' speed, for the boot report. After <see cref="ApplyPowerProfile"/>.</summary>
        static abstract string SpeedControlName { get; }

        /// <summary>
        /// Points this CPU's per-CPU register at <paramref name="local"/> (x64 GS base, arm64 <c>TPIDR_EL1</c>,
        /// riscv64 <c>tp</c>). Once per CPU, before anything reads <see cref="CpuLocal"/>.
        /// </summary>
        static abstract void SetCpuLocal(CpuLocal* local);

        /// <summary>This CPU's block. Stable only while the caller cannot move to another CPU (interrupts masked).</summary>
        static abstract CpuLocal* CpuLocal { get; }

        /// <summary>
        /// Where this CPU sits (#25): read on the CPU it describes (x64 runs CPUID), from CPUID, the ACPI PPTT
        /// and SRAT, or the device tree, as the architecture and platform offer. Called once per CPU after its
        /// interrupt set-up.
        /// </summary>
        static abstract void DescribeThisCpu(PlatformAccess* platform, out CpuPlace place);

        /// <summary>Stops this CPU for good, with interrupts masked. Never returns.</summary>
        static abstract void Halt();

        /// <summary>What is done about Meltdown and Spectre v2 on this CPU (#32, #113), after <see cref="GuardSpeculation"/>.</summary>
        static abstract SpeculationReport Speculation { get; }

        /// <summary>
        /// Turns on what this CPU has against speculative execution (#113), before it runs any program. On each CPU, and again when one
        /// has restarted or slept. <paramref name="platform"/>: for firmware that does it.
        /// </summary>
        static abstract void GuardSpeculation(PlatformAccess* platform);

        /// <summary>
        /// Where the CPU can (arm64 with PAC, #105): from here on every function that saves its return address signs it with this key, and
        /// checks it before it returns. Then, everywhere, goes on in <paramref name="next"/>, which never returns, since what is on the
        /// stack already is not signed. Once, on the boot CPU, before the first thread and the first other CPU.
        /// </summary>
        static abstract void StartSigningReturns(ulong keyLow, ulong keyHigh, delegate*<Requests*, ImageLayout*, void> next, Requests* requests, ImageLayout* layout);

        /// <summary>The key with which the program that this CPU runs next signs its return addresses. Interrupts masked.</summary>
        static abstract void SetProgramKey(ulong keyLow, ulong keyHigh);

        /// <summary>
        /// Before this CPU runs another program than last time (#113): no branch of the last one's steers one of the next one's.
        /// Interrupts masked.
        /// </summary>
        static abstract void SeparatePrograms();

        /// <summary>
        /// The <paramref name="index"/>th range of I/O ports the kernel itself drives (#54, x86), which are never carved for a
        /// driver; false past the last.
        /// </summary>
        static abstract bool TryGetKernelPorts(int index, out ulong first, out ulong count);

        /// <summary>Whether the architecture has I/O ports (x86): IoPortGrant works only then (#54).</summary>
        static abstract bool HasIoPorts { get; }

        /// <summary>
        /// The running process's I/O permission bitmap (#54, x86): 8 KiB, a set bit closing a port, or null for none, so
        /// every port faults in user mode. <paramref name="key"/> changes whenever the bitmap does. A no-op elsewhere.
        /// </summary>
        static abstract void SetIoPermissions(byte* bitmap, ulong key);

        /// <summary>One read of exactly 1, 2, 4 or 8 bytes, naturally aligned, at kernel address <paramref name="address"/> (#63).</summary>
        static abstract ulong ReadDevice(ulong address, int bytes);

        /// <summary>One write of exactly 1, 2, 4 or 8 bytes, naturally aligned, at kernel address <paramref name="address"/> (#63).</summary>
        static abstract void WriteDevice(ulong address, int bytes, ulong value);

        /// <summary>One read of 1, 2 or 4 bytes from an I/O port (#63); only where <see cref="HasIoPorts"/>.</summary>
        static abstract uint ReadPort(ushort port, int bytes);

        /// <summary>One write of 1, 2 or 4 bytes to an I/O port (#63); only where <see cref="HasIoPorts"/>.</summary>
        static abstract void WritePort(ushort port, int bytes, uint value);

        /// <summary>
        /// Makes DMA memory at kernel address <paramref name="address"/> coherent with devices that do not snoop the caches
        /// (#54): cleaned before a device reads it (direction 1), invalidated after it wrote (2). An ordering barrier where DMA
        /// is coherent.
        /// </summary>
        static abstract void SyncDma(ulong address, ulong bytes, ulong direction);
    }
}
