using System;
using System.Runtime.CompilerServices;

namespace Internal.Runtime.Text
{
    /// <summary>
    /// Reads <c>float</c> and <c>double</c> (#121) as .NET does by default in the invariant culture: the nearest number, and the even one of two that are as near, for
    /// any number of digits. Exact: the text is a fraction of two whole numbers, which is divided bit by bit. Pure: compiled into the corlib and into
    /// tests/Host.
    /// </summary>
    internal static class FloatParsing
    {
        // The middle between two doubles has at most 768 digits: of what comes after those only whether it is 0 counts.
        private const int MostDigits = 768;
        private const int Words = 128;                      // 10^(326 + 769), and as much again for doubling it

        private const int HighestPoint = 310;               // 0.1 * 10^310 is too large for a double,
        private const int LowestPoint = -326;               // and 10^-326 less than half of the smallest

        private const int MostExponent = 1_000_000;

        /// <summary>The bits of the number in <paramref name="text"/>; false when it is none.</summary>
        public static bool TryParse(ReadOnlySpan<char> text, in FloatKind kind, out ulong bits)
        {
            bits = 0;
            var at = 0;
            var end = text.Length;
            while (at < end && IsSpace(text[at]))
                at++;
            while (end > at && IsSpace(text[end - 1]))
                end--;
            text = text.Slice(at, end - at);

            ulong sign = 0;
            at = 0;
            if (text.Length > 0 && text[0] is '-' or '+')
            {
                sign = text[0] == '-' ? kind.SignBit : 0;
                at = 1;
            }

            if (IsName(text, at, "Infinity"))
            {
                bits = sign | kind.InfinityBits;
                return true;
            }

            if (IsName(text, at, "NaN"))
            {
                // .NET's NaN has the sign bit set, and "-NaN" is the same.
                bits = kind.SignBit | kind.InfinityBits | (1UL << (kind.MantissaBits - 1));
                return true;
            }

            if (!TryReadDigits(text, at, out var digits))
                return false;
            bits = sign | Nearest(text, digits, kind);
            return true;
        }

        private struct Digits
        {
            /// <summary>From the first that is not 0, to after the last that is not.</summary>
            public int First;
            public int End;
            public int Count;

            /// <summary>Where the decimal point is: after that many of them. The value is 0.DIGITS * 10^Point.</summary>
            public int Point;
        }

        private static bool TryReadDigits(ReadOnlySpan<char> text, int at, out Digits digits)
        {
            digits = default;
            var isAny = false;
            var isAfterPoint = false;
            var zeros = 0;              // since the last digit that is not 0
            for (; at < text.Length; at++)
            {
                var c = text[at];
                if (c == '.' && !isAfterPoint)
                {
                    isAfterPoint = true;
                    continue;
                }

                if (c == ',' && isAny && !isAfterPoint)
                    continue;
                if (c < '0' || c > '9')
                    break;
                isAny = true;
                if (c == '0' && digits.Count == 0)
                {
                    if (isAfterPoint)
                        digits.Point--;
                    continue;
                }

                if (!isAfterPoint)
                    digits.Point++;
                if (c == '0')
                {
                    zeros++;
                    continue;
                }

                if (digits.Count == 0)
                    digits.First = at;
                digits.Count += zeros + 1;
                zeros = 0;
                digits.End = at + 1;
            }

            if (!isAny)
                return false;
            return at == text.Length || TryReadExponent(text, at, ref digits);
        }

        private static bool TryReadExponent(ReadOnlySpan<char> text, int at, ref Digits digits)
        {
            if (text[at] is not ('e' or 'E'))
                return false;
            at++;
            var isNegative = at < text.Length && text[at] == '-';
            if (at < text.Length && text[at] is '-' or '+')
                at++;
            if (at == text.Length)
                return false;
            var exponent = 0;
            for (; at < text.Length; at++)
            {
                if (text[at] < '0' || text[at] > '9')
                    return false;
                if (exponent < MostExponent)
                    exponent = exponent * 10 + text[at] - '0';
            }

            digits.Point += isNegative ? -exponent : exponent;
            return true;
        }

        private static ulong Nearest(ReadOnlySpan<char> text, in Digits digits, in FloatKind kind)
        {
            if (digits.Count == 0 || digits.Point < LowestPoint)
                return 0;
            if (digits.Point > HighestPoint)
                return kind.InfinityBits;

            if (TryExactly(text, digits, kind, out var exact))
                return exact;

            // number / divisor is the value. A digit beyond the most that count stands for all that follow it: the last is not 0.
            Span<uint> memory = stackalloc uint[2 * Words];
            var number = new WholeNumber(memory.Slice(0, Words), 0);
            var divisor = new WholeNumber(memory.Slice(Words, Words), 1);
            var used = 0;
            for (var i = digits.First; i < digits.End && used < MostDigits; i++)
            {
                if (text[i] is '.' or ',')
                    continue;
                number.Multiply(10, (uint)(text[i] - '0'));
                used++;
            }

            if (digits.Count > MostDigits)
            {
                number.Multiply(10, 1);
                used++;
            }

            var power = digits.Point - used;
            if (power >= 0)
                number.MultiplyByPowerOfTen(power);
            else
                divisor.MultiplyByPowerOfTen(-power);
            return Divide(ref number, ref divisor, kind);
        }

        // When both the digits and the power of ten are numbers of the kind without rounding, one multiplication or division gives the nearest (Clinger, "How
        // to Read Floating Point Numbers Accurately", 1990).
        private static bool TryExactly(ReadOnlySpan<char> text, in Digits digits, in FloatKind kind, out ulong bits)
        {
            bits = 0;
            var isDouble = kind.MantissaBits == FloatKind.Double.MantissaBits;
            var power = digits.Point - digits.Count;
            var size = power < 0 ? -power : power;
            if (digits.Count > (isDouble ? 15 : 7) || size > (isDouble ? 22 : 10))
                return false;
            long number = 0;
            for (var i = digits.First; i < digits.End; i++)
            {
                if (text[i] is not ('.' or ','))
                    number = number * 10 + text[i] - '0';
            }

            if (isDouble)
            {
                var factor = 1.0;
                for (; size > 0; size--)
                    factor *= 10;
                var value = power < 0 ? number / factor : number * factor;
                bits = Unsafe.As<double, ulong>(ref value);
            }
            else
            {
                var factor = 1f;
                for (; size > 0; size--)
                    factor *= 10;
                var value = power < 0 ? number / factor : number * factor;
                bits = Unsafe.As<float, uint>(ref value);
            }

            return true;
        }

        private static ulong Divide(ref WholeNumber number, ref WholeNumber divisor, in FloatKind kind)
        {
            // So that 1 <= number / divisor < 2, times 2^exponent.
            var exponent = number.BitLength - divisor.BitLength;
            if (exponent > 0)
                divisor.ShiftLeft(exponent);
            else
                number.ShiftLeft(-exponent);
            if (number.CompareTo(divisor) < 0)
            {
                number.ShiftLeft(1);
                exponent--;
            }

            // The smallest numbers have fewer bits. With none left it is still to be rounded.
            var count = kind.MantissaBits + 1;
            if (exponent - kind.MantissaBits < kind.LeastExponent)
                count = exponent - kind.LeastExponent + 1;
            if (count < 0)
                return 0;
            ulong mantissa = 0;
            for (var i = 0; i < count; i++)
            {
                mantissa <<= 1;
                if (number.CompareTo(divisor) >= 0)
                {
                    number.Subtract(divisor);
                    mantissa |= 1;
                }

                number.ShiftLeft(1);
            }

            // number is now twice what is left.
            var half = number.CompareTo(divisor);
            ulong bits;
            if (count <= kind.MantissaBits)
                bits = mantissa;
            else
                bits = ((ulong)(exponent - kind.MantissaBits - kind.LeastExponent) << kind.MantissaBits) + mantissa;
            // One more is the next number in any case: bits carry over into the exponent, and from the largest number to infinity.
            if (half > 0 || (half == 0 && (mantissa & 1) != 0))
                bits++;
            return bits < kind.InfinityBits ? bits : kind.InfinityBits;
        }

        private static bool IsName(ReadOnlySpan<char> text, int at, string name)
        {
            if (text.Length - at != name.Length)
                return false;
            for (var i = 0; i < name.Length; i++)
            {
                if ((text[at + i] | 0x20) != (name[i] | 0x20))
                    return false;
            }

            return true;
        }

        private static bool IsSpace(char c) => c == ' ' || (c >= '\t' && c <= '\r');
    }
}
