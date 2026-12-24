namespace DotKernel.Interfaces
{
    /// <summary>The numbers a driver may ask the firmware for (#67), each an object of its device (ACPI 6.x); any other cannot be named.</summary>
    public enum AcpiValue : byte
    {
        None = 0,

        /// <summary><c>_STA</c>: what is there; bit 4 of a battery's says that one is in the bay.</summary>
        Status = 1,

        /// <summary><c>_PSR</c>: 1 when the adapter gives power.</summary>
        AcOnline = 2,

        /// <summary><c>_LID</c>: 0 when it is closed.</summary>
        LidOpen = 3,

        /// <summary><c>_TMP</c>, and the limits after it, in tenths of a kelvin.</summary>
        Temperature = 4,

        /// <summary><c>_CRT</c>: the machine is to be shut down.</summary>
        CriticalLimit = 5,

        /// <summary><c>_HOT</c>: the machine is to be put to sleep, saving its memory.</summary>
        HotLimit = 6,

        /// <summary><c>_PSV</c>: the processors are to be slowed.</summary>
        PassiveLimit = 7,

        /// <summary><c>_AC0</c> to <c>_AC9</c>: from here on the fans of that level run; level 0 is the hottest.</summary>
        FanLimit = 8,

        /// <summary><c>_TZP</c>: how often to look at the temperature, in tenths of a second.</summary>
        PollPeriod = 9,
    }

    public static class AcpiObjects
    {
        /// <summary>How many levels of fans a thermal zone can have.</summary>
        public const byte FanLevels = 10;

        /// <summary>What the firmware does not know of a battery.</summary>
        public const uint Unknown = uint.MaxValue;
    }
}
