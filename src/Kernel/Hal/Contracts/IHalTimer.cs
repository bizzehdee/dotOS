namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// Time (plan §3.1): a monotonic clock, and this CPU's one-shot timer, whose expiry arrives as an
    /// <see cref="InterruptKind.Timer"/> interrupt. Initialised after <see cref="IHalIrq"/>.
    /// </summary>
    internal unsafe interface IHalTimer
    {
        /// <summary>Finds, calibrates where needed, and chooses the clock and timer. False when there is none.</summary>
        static abstract bool Initialise(PlatformAccess* platform);

        /// <summary>The clock's counter, for the boot report ("TSC", "HPET", "CNTVCT", "time").</summary>
        static abstract string ClockName { get; }

        /// <summary>Clock counts per second.</summary>
        static abstract ulong ClockFrequency { get; }

        /// <summary>The clock's counter: monotonic, never wrapping in practice.</summary>
        static abstract ulong ReadClock();

        /// <summary>The one-shot timer, for the boot report ("LAPIC", "CNTV", "Sstc", "SBI").</summary>
        static abstract string TimerName { get; }

        /// <summary>The timer's counts per second.</summary>
        static abstract ulong TimerFrequency { get; }

        /// <summary>What the timer was calibrated against, or "" when its frequency is known.</summary>
        static abstract string CalibrationSource { get; }

        /// <summary>A warning for the boot report about the clock or timer, or "".</summary>
        static abstract string Warning { get; }

        /// <summary>Sets up another CPU's one-shot timer as it starts (#24), with the boot CPU's calibration.</summary>
        static abstract void InitialiseCpu();

        /// <summary>Makes the timer interrupt this CPU once, <paramref name="nanoseconds"/> from now (at least one count).</summary>
        static abstract void ArmOneShot(ulong nanoseconds);

        /// <summary>Cancels an armed one-shot.</summary>
        static abstract void Disarm();
    }
}
