namespace DotKernel.Hal.X64
{
    // The HPET's main counter (IA-PC HPET 1.0a, "Register Definitions"), used to calibrate and, when no
    // invariant TSC exists, as the clock. Its timers are not used. ENABLE_CNF is at 0x10, not the 0x04
    // the specification's own driver steps name.
    internal static class Hpet
    {
        public const ulong MmioBytes = 0x400;

        private const ulong RegisterCapabilities = 0x000;
        private const ulong RegisterConfiguration = 0x010;
        private const ulong RegisterMainCounter = 0x0F0;
        private const uint ConfigurationEnable = 1u << 0;
        private const uint ConfigurationLegacyRoute = 1u << 1;
        private const ulong CapabilityCounter64 = 1UL << 13;

        private static ulong s_mmio;

        public static ulong Frequency { get; private set; }

        public static bool Is64Bit { get; private set; }

        /// <summary>Starts the main counter at <paramref name="mmio"/>, with legacy replacement routing off. False if the period is invalid.</summary>
        public static bool Start(ulong mmio)
        {
            var capabilities = Instructions.MmioRead64(mmio + RegisterCapabilities);
            var period = (uint)(capabilities >> 32);
            if (period == 0 || period > 100_000_000)       // the specification's limit: 100 ns
                return false;

            s_mmio = mmio;
            Frequency = TimerCalibration.HpetFrequency(period);
            Is64Bit = (capabilities & CapabilityCounter64) != 0;
            Restart();
            return true;
        }

        public static bool IsStarted => s_mmio != 0;

        /// <summary>Has the counter run, as after a sleep (#109).</summary>
        public static void Restart()
        {
            var configuration = Instructions.MmioRead32(s_mmio + RegisterConfiguration);
            Instructions.MmioWrite32(s_mmio + RegisterConfiguration, (configuration & ~ConfigurationLegacyRoute) | ConfigurationEnable);
        }

        // A 32-bit counter reads 0 in the upper half.
        public static ulong Read() => Instructions.MmioRead64(s_mmio + RegisterMainCounter);
    }
}
