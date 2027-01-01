using System;

namespace Internal.Runtime.Text
{
    /// <summary>
    /// Integer formatting and parsing for the corlib's primitive types (#44), invariant culture only. Formats are "" or "G"
    /// (decimal), "D" with an optional minimum digit count, and "X"/"x" (hex, upper or lower case) with an optional digit
    /// count; parsing takes optional surrounding white space, an optional sign for decimal, and refuses overflow. Signed
    /// values in hex are their two's complement in the type's width, as in .NET. Pure: compiled into the corlib and into
    /// tests/Host, so it uses only what both have.
    /// </summary>
    internal static class NumberFormatting
    {
        /// <summary>A format string's kind ('D' or 'X' or 'x') and minimum digits; false for any other format.</summary>
        public static bool TryReadFormat(ReadOnlySpan<char> format, out char kind, out int digits)
        {
            kind = 'D';
            digits = 0;
            if (format.Length == 0)
                return true;
            var letter = format[0];
            if (letter == 'D' || letter == 'd' || letter == 'G' || letter == 'g')
                kind = 'D';
            else if (letter == 'X' || letter == 'x')
                kind = letter;
            else
                return false;
            for (var i = 1; i < format.Length; i++)
            {
                var c = format[i];
                if (c < '0' || c > '9' || digits > 99)
                    return false;
                digits = digits * 10 + (c - '0');
            }

            return true;
        }

        /// <summary>
        /// Writes <paramref name="magnitude"/>, after a '-' if <paramref name="negative"/>, in decimal or hex with at least
        /// <paramref name="digits"/> digits. False, with nothing written, when it does not fit.
        /// </summary>
        public static bool TryFormat(ulong magnitude, bool negative, char kind, int digits, Span<char> destination, out int written)
        {
            written = 0;
            var hex = kind == 'X' || kind == 'x';
            var count = CountDigits(magnitude, hex);
            if (count < digits)
                count = digits;
            var length = count + (negative ? 1 : 0);
            if (length > destination.Length)
                return false;

            var at = length;
            var letters = kind == 'x' ? 'a' : 'A';
            for (var i = 0; i < count; i++)
            {
                int digit;
                if (hex)
                {
                    digit = (int)(magnitude & 0xF);
                    magnitude >>= 4;
                }
                else
                {
                    digit = (int)(magnitude % 10);
                    magnitude /= 10;
                }

                destination[--at] = (char)(digit < 10 ? '0' + digit : letters + digit - 10);
            }

            if (negative)
                destination[0] = '-';
            written = length;
            return true;
        }

        /// <summary>A signed value: decimal with its sign, or hex as its two's complement in <paramref name="bits"/> bits.</summary>
        public static bool TryFormatSigned(long value, int bits, char kind, int digits, Span<char> destination, out int written)
        {
            if (kind == 'X' || kind == 'x')
            {
                var mask = bits == 64 ? ~0UL : (1UL << bits) - 1;
                return TryFormat((ulong)value & mask, false, kind, digits, destination, out written);
            }

            var negative = value < 0;
            var magnitude = negative ? (ulong)(-(value + 1)) + 1 : (ulong)value;
            return TryFormat(magnitude, negative, kind, digits, destination, out written);
        }

        /// <summary>An unsigned number up to <paramref name="max"/>: decimal (with an optional '+') or, if <paramref name="hex"/>, hex digits only.</summary>
        public static bool TryParseUnsigned(ReadOnlySpan<char> text, bool hex, ulong max, out ulong value)
        {
            value = 0;
            text = TrimSpaces(text);
            if (!hex && text.Length > 0 && text[0] == '+')
                text = text.Slice(1);
            return TryParseDigits(text, hex, max, out value);
        }

        /// <summary>
        /// A signed number in [<paramref name="min"/>, <paramref name="max"/>]: decimal with an optional sign, or hex as
        /// the two's complement in <paramref name="bits"/> bits.
        /// </summary>
        public static bool TryParseSigned(ReadOnlySpan<char> text, bool hex, int bits, long min, long max, out long value)
        {
            value = 0;
            text = TrimSpaces(text);
            if (hex)
            {
                var mask = bits == 64 ? ~0UL : (1UL << bits) - 1;
                if (!TryParseDigits(text, true, mask, out var raw))
                    return false;
                var sign = 1UL << (bits - 1);
                value = (raw & sign) != 0 ? (long)(raw | ~mask) : (long)raw;
                return true;
            }

            var negative = false;
            if (text.Length > 0 && (text[0] == '-' || text[0] == '+'))
            {
                negative = text[0] == '-';
                text = text.Slice(1);
            }

            var limit = negative ? (ulong)(-(min + 1)) + 1 : (ulong)max;
            if (!TryParseDigits(text, false, limit, out var magnitude))
                return false;
            value = negative ? (long)(0 - magnitude) : (long)magnitude;
            return true;
        }

        /// <summary>Whether it is a whole number, of any size.</summary>
        public static bool IsNumber(ReadOnlySpan<char> text, bool hex)
        {
            text = TrimSpaces(text);
            if (!hex && text.Length > 0 && (text[0] == '-' || text[0] == '+'))
                text = text.Slice(1);
            for (var i = 0; i < text.Length; i++)
            {
                var digit = DigitValue(text[i]);
                if (digit < 0 || digit >= (hex ? 16 : 10))
                    return false;
            }

            return text.Length > 0;
        }

        private static bool TryParseDigits(ReadOnlySpan<char> text, bool hex, ulong max, out ulong value)
        {
            value = 0;
            if (text.Length == 0)
                return false;
            var radix = hex ? 16UL : 10UL;
            for (var i = 0; i < text.Length; i++)
            {
                var digit = DigitValue(text[i]);
                if (digit < 0 || (ulong)digit >= radix)
                    return false;
                if (value > (max - (ulong)digit) / radix)
                    return false;
                value = value * radix + (ulong)digit;
            }

            return true;
        }

        private static int DigitValue(char c)
        {
            if (c >= '0' && c <= '9')
                return c - '0';
            if (c >= 'a' && c <= 'f')
                return c - 'a' + 10;
            if (c >= 'A' && c <= 'F')
                return c - 'A' + 10;
            return -1;
        }

        private static ReadOnlySpan<char> TrimSpaces(ReadOnlySpan<char> text)
        {
            var start = 0;
            var end = text.Length;
            while (start < end && IsSpace(text[start]))
                start++;
            while (end > start && IsSpace(text[end - 1]))
                end--;
            return text.Slice(start, end - start);
        }

        private static bool IsSpace(char c) => c == ' ' || (c >= '\t' && c <= '\r');

        private static int CountDigits(ulong value, bool hex)
        {
            var count = 1;
            if (hex)
            {
                while ((value >>= 4) != 0)
                    count++;
            }
            else
            {
                while ((value /= 10) != 0)
                    count++;
            }

            return count;
        }
    }
}
