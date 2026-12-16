using DotKernel.Hal.Limine;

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
        /// Turns on the FP/SIMD state and the protections this CPU supports (plan P1). Called once, after
        /// the baseline check has passed.
        /// </summary>
        static abstract void EnableFeatures();

        /// <summary>How many features <see cref="GetFeature"/> reports.</summary>
        static abstract int FeatureCount { get; }

        /// <summary>The feature at <paramref name="index"/> (0 to <see cref="FeatureCount"/> − 1), in a fixed order.</summary>
        static abstract CpuFeature GetFeature(int index);

        /// <summary>
        /// Executes an instruction the architecture defines as permanently undefined (x64 <c>ud2</c>,
        /// arm64 <c>udf #0</c>), so the CPU takes an invalid-instruction trap at once.
        /// </summary>
        static abstract void RaiseInvalidInstruction();

        /// <summary>Stops this CPU for good, with interrupts masked. Never returns.</summary>
        static abstract void Halt();
    }
}
