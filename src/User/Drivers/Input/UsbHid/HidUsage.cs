#nullable enable
namespace DotKernel.Drivers.Usb.Hid
{
    /// <summary>What a control is for (HID Usage Tables 1.6): its page in the upper half, and its number there.</summary>
    internal static class HidUsage
    {
        public const uint Pointer = 0x1_0001;
        public const uint Mouse = 0x1_0002;
        public const uint Keyboard = 0x1_0006;
        public const uint Keypad = 0x1_0007;
        public const uint X = 0x1_0030;
        public const uint Y = 0x1_0031;
        public const uint Wheel = 0x1_0038;
        public const uint Pan = 0xC_0238;

        public const uint KeyPage = 7;
        public const uint ButtonPage = 9;

        /// <summary>Keyboard ErrorRollOver, POSTFail and ErrorUndefined: too many keys are down for it to say which.</summary>
        public const uint FirstKeyError = 1;
        public const uint LastKeyError = 3;

        public static uint PageOf(uint usage) => usage >> 16;

        public static uint NumberOf(uint usage) => usage & 0xFFFF;
    }

    /// <summary>Usages that follow each other; often one.</summary>
    internal readonly struct HidUsageRange
    {
        public HidUsageRange(uint first, uint last)
        {
            First = first;
            Last = last;
        }

        public uint First { get; }

        public uint Last { get; }

        public uint Count => Last - First + 1;
    }
}
