#nullable enable
using DotKernel.AcpiSubsystem.Aml;

namespace DotKernel.AcpiSubsystem.Devices
{
    /// <summary>
    /// Text the firmware gives for a device (#65), made safe: match keys are lines, so text with a line break in it could add one of
    /// its own, such as a bus's.
    /// </summary>
    internal static class DeviceText
    {
        private const int MostCharacters = 64;
        private const int MostIdCharacters = 16;

        /// <summary>The id a <c>_HID</c> or <c>_CID</c> holds, such as <c>PNP0C09</c>; null when it is not one.</summary>
        public static string? Id(AmlObject? value)
        {
            if (value is AmlInteger number)
                return FromEisa((uint)number.Value);
            if (!(value is AmlString { Data: var data }) || data.Length == 0 || data.Length > MostIdCharacters)
                return null;
            foreach (var character in data)
            {
                if (!IsLetterOrDigit(character))
                    return null;
            }

            return AmlTables.Text(data, 0, data.Length);
        }

        /// <summary>A <c>_UID</c>; null when it is neither a number nor text.</summary>
        public static string? Uid(AmlObject? value) => value switch
        {
            AmlInteger number => number.Value.ToString(),
            AmlString text => Safe(text.Data, 0, text.Data.Length),
            _ => null,
        };

        /// <summary>Text to show a person, such as a battery's model: printable ASCII, without the spaces it is filled up with.</summary>
        public static string Shown(AmlObject? value)
        {
            if (!(value is AmlString { Data: var data }))
                return string.Empty;
            var text = new char[data.Length < MostCharacters ? data.Length : MostCharacters];
            for (var i = 0; i < text.Length; i++)
                text[i] = data[i] is >= (byte)' ' and <= (byte)'~' ? (char)data[i] : '?';
            return new string(text).Trim();
        }

        /// <summary>The text with every character but letters, digits and those of paths replaced.</summary>
        public static string Safe(byte[] data, int at, int length)
        {
            var text = new char[length < MostCharacters ? length : MostCharacters];
            for (var i = 0; i < text.Length; i++)
                text[i] = IsLetterOrDigit(data[at + i]) || data[at + i] is (byte)'\\' or (byte)'.' or (byte)'_' or (byte)'-' or (byte)'^' ? (char)data[at + i] : '_';
            return new string(text);
        }

        // Three letters of five bits and four hexadecimal digits, the most significant byte first.
        private static string? FromEisa(uint value)
        {
            var swapped = value << 24 | (value & 0xFF00) << 8 | (value >> 8 & 0xFF00) | value >> 24;
            var text = new char[7];
            for (var i = 0; i < 3; i++)
            {
                var letter = swapped >> (26 - 5 * i) & 0x1F;
                if (letter is 0 or > 26)
                    return null;
                text[i] = (char)('A' + letter - 1);
            }

            for (var i = 0; i < 4; i++)
                text[3 + i] = "0123456789ABCDEF"[(int)(swapped >> (12 - 4 * i) & 0xF)];
            return new string(text);
        }

        private static bool IsLetterOrDigit(byte c) => c is >= (byte)'0' and <= (byte)'9' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z';
    }
}
