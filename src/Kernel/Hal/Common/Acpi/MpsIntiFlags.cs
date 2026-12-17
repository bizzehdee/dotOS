namespace DotKernel.Hal.Acpi
{
    // The MPS INTI flags of MADT overrides and NMI entries (ACPI spec, "MPS INTI Flags"): bits 1:0 the
    // polarity, bits 3:2 the trigger mode. "Conforms" means the bus's default: for ISA, active high and
    // edge-triggered.
    internal readonly struct MpsIntiFlags
    {
        private const int PolarityActiveHigh = 0b01;
        private const int PolarityActiveLow = 0b11;
        private const int TriggerEdge = 0b01;
        private const int TriggerLevel = 0b11;

        public MpsIntiFlags(ushort value) => Value = value;

        public ushort Value { get; }

        /// <summary>True for active low; <paramref name="busDefault"/> when the entry conforms to the bus.</summary>
        public bool IsActiveLow(bool busDefault) => (Value & 0b11) switch
        {
            PolarityActiveLow => true,
            PolarityActiveHigh => false,
            _ => busDefault,
        };

        /// <summary>True for level-triggered; <paramref name="busDefault"/> when the entry conforms to the bus.</summary>
        public bool IsLevelTriggered(bool busDefault) => ((Value >> 2) & 0b11) switch
        {
            TriggerLevel => true,
            TriggerEdge => false,
            _ => busDefault,
        };
    }
}
