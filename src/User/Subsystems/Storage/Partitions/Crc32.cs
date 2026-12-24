#nullable enable
using System.Text;

namespace DotKernel.StorageSubsystem
{
    /// <summary>The checksum of a GPT (#71): CRC-32 with the reflected polynomial 0xEDB88320. It finds damage, not forgery.</summary>
    internal static class Crc32
    {
        private const uint Polynomial = 0xEDB8_8320;

        public static uint Of(byte[] bytes, int at, int count)
        {
            var value = uint.MaxValue;
            for (var i = at; i < at + count; i++)
            {
                value ^= bytes[i];
                for (var bit = 0; bit < 8; bit++)
                    value = (value & 1) != 0 ? value >> 1 ^ Polynomial : value >> 1;
            }

            return ~value;
        }
    }

    internal static class Hex
    {
        public static void Append(StringBuilder text, byte value)
        {
            const string digits = "0123456789ABCDEF";
            text.Append(digits[value >> 4]);
            text.Append(digits[value & 0xF]);
        }
    }
}
