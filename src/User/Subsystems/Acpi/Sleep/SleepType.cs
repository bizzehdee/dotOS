#nullable enable
namespace DotKernel.AcpiSubsystem.Sleep
{
    /// <summary>What the sleep-type bits of the PM1a and PM1b control registers take for one state (#68; ACPI 6.x, "\_Sx").</summary>
    internal readonly struct SleepType
    {
        /// <summary>The field in the registers has three bits.</summary>
        private const ulong Largest = 7;

        private SleepType(byte a, byte b)
        {
            A = a;
            B = b;
        }

        public byte A { get; }

        public byte B { get; }

        public static bool TryMake(ulong a, ulong b, out SleepType type)
        {
            var isValid = a <= Largest && b <= Largest;
            type = isValid ? new SleepType((byte)a, (byte)b) : default;
            return isValid;
        }

        /// <summary>From a package with one integer, which holds both.</summary>
        public static bool TryMakeFromOne(ulong both, out SleepType type) => TryMake(both & byte.MaxValue, both >> 8 & byte.MaxValue, out type);
    }
}
