#nullable enable
namespace DotKernel.AcpiSubsystem.Aml
{
    /// <summary>The header every ACPI table starts with (ACPI 6.x, "System Description Table Header").</summary>
    internal static class AmlTables
    {
        public const int HeaderBytes = 36;
        public const int LengthOffset = 4;

        private const int RevisionOffset = 8;

        public static uint ReadUInt32(byte[] data, int at) =>
            data[at] | (uint)data[at + 1] << 8 | (uint)data[at + 2] << 16 | (uint)data[at + 3] << 24;

        public static byte Revision(byte[] table) => table[RevisionOffset];

        /// <summary>The length in the header of the table at the start of <paramref name="data"/>, if it is all there.</summary>
        public static bool TryLength(byte[] data, out int length)
        {
            length = 0;
            if (data.Length < HeaderBytes)
                return false;
            var given = ReadUInt32(data, LengthOffset);
            if (given < HeaderBytes || given > (uint)data.Length)
                return false;
            length = (int)given;
            return true;
        }

        /// <summary>Whether <paramref name="table"/> is one whole table with the right checksum.</summary>
        public static bool IsValid(byte[] table)
        {
            if (!TryLength(table, out var length) || length != table.Length)
                return false;
            byte sum = 0;
            for (var i = 0; i < length; i++)
                sum += table[i];
            return sum == 0;
        }

        /// <summary>A fixed-width name without the spaces or zeros that fill it.</summary>
        public static string Text(byte[] data, int at, int width)
        {
            while (width > 0 && (data[at + width - 1] == 0 || data[at + width - 1] == ' '))
                width--;
            var text = new char[width];
            for (var i = 0; i < width; i++)
                text[i] = (char)data[at + i];
            return new string(text);
        }
    }
}
