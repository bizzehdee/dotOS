namespace DotKernel.Core.Debug
{
    // Text output on the early serial console, for boot messages and panics. Writes lines ending in
    // CR LF and replaces anything outside ASCII with '?', since the console is a plain serial port.
    internal static class KernelLog
    {
        public static void WriteLine(string text)
        {
            Write(text);
            WriteLine();
        }

        public static void WriteLine()
        {
            HalPlatform.ConsoleWrite((byte)'\r');
            HalPlatform.ConsoleWrite((byte)'\n');
        }

        public static void Write(string text)
        {
            for (var i = 0; i < text.Length; i++)
                HalPlatform.ConsoleWrite(text[i] < 0x80 ? (byte)text[i] : (byte)'?');
        }

        // Text held as bytes, such as a symbol name; anything outside printable ASCII becomes '?'.
        public static unsafe void WriteAscii(byte* text, int length)
        {
            for (var i = 0; i < length; i++)
                HalPlatform.ConsoleWrite(text[i] >= 0x20 && text[i] < 0x7F ? text[i] : (byte)'?');
        }

        // "0x" and at least `digits` lowercase hex digits, zero-padded; more when the value needs them.
        public static void WriteHex(ulong value, int digits)
        {
            HalPlatform.ConsoleWrite((byte)'0');
            HalPlatform.ConsoleWrite((byte)'x');
            var significant = 1;
            while (significant < 16 && (value >> (significant * 4)) != 0)
                significant++;
            for (var i = significant > digits ? significant : digits; i > 0; i--)
            {
                var nibble = (int)(value >> ((i - 1) * 4)) & 0xF;
                HalPlatform.ConsoleWrite((byte)(nibble < 10 ? '0' + nibble : 'a' + nibble - 10));
            }
        }

        public static void WriteDecimal(ulong value)
        {
            ulong divisor = 1;
            while (value / divisor >= 10)
                divisor *= 10;
            for (; divisor > 0; divisor /= 10)
                HalPlatform.ConsoleWrite((byte)('0' + (int)(value / divisor % 10)));
        }

        // The size in the largest of bytes, KiB, MiB or GiB that gives at least 1, rounded down.
        public static void WriteSize(ulong bytes)
        {
            const ulong KiB = 1024, MiB = KiB * 1024, GiB = MiB * 1024;
            if (bytes >= GiB)
                WriteSize(bytes / GiB, " GiB");
            else if (bytes >= MiB)
                WriteSize(bytes / MiB, " MiB");
            else if (bytes >= KiB)
                WriteSize(bytes / KiB, " KiB");
            else
                WriteSize(bytes, " bytes");
        }

        private static void WriteSize(ulong amount, string unit)
        {
            WriteDecimal(amount);
            Write(unit);
        }
    }
}
