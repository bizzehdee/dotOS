using System;

namespace Internal.Runtime.Text
{
    /// <summary>
    /// Text for <c>float</c> and <c>double</c> (#121), as .NET writes it in the invariant culture: the fewest digits that read back as the same number, or
    /// <c>G</c>, <c>F</c> and <c>E</c> with a number of digits, rounded from the exact value. Exact arithmetic throughout (Steele and White, "How to
    /// Print Floating-Point Numbers Accurately", 1990). Pure: compiled into the corlib and into tests/Host.
    /// </summary>
    internal static class FloatFormatting
    {
        /// <summary>Room for every result: the 309 digits before the point of the largest double, 99 after it, the point and a sign.</summary>
        public const int LongestText = 420;

        private const int MostDigits = 99;
        private const int ShortestDigits = 17;
        private const int Words = 40;                       // 2^1074 * 10 and 10^324 * 2^54 fit
        private const int AllDigits = 309 + MostDigits + 1;

        private const int DefaultDecimals = 2;              // of F
        private const int DefaultExponentialDecimals = 6;   // of E

        // How many digits were found, which are in memory of TryFormat's.
        private struct Digits
        {
            public int Count;

            /// <summary>Where the decimal point is: after that many digits. The value is 0.DIGITS * 10^Point.</summary>
            public int Point;
        }

        /// <summary>Writes a number. False when it does not fit or the format is none of those.</summary>
        public static bool TryFormat(ulong bits, in FloatKind kind, ReadOnlySpan<char> format, Span<char> destination, out int written)
        {
            written = 0;
            if (!TryReadFormat(format, out var letter, out var precision))
                return false;
            var output = new Output { Text = destination };
            var isNegative = (bits & kind.SignBit) != 0;
            bits &= ~kind.SignBit;
            if (bits >= kind.InfinityBits)
            {
                if (bits != kind.InfinityBits)
                    output.Add("NaN");
                else
                    output.Add(isNegative ? "-Infinity" : "Infinity");
                written = output.Length;
                return output.Fits;
            }

            if (isNegative)
                output.Add('-');
            Span<char> text = stackalloc char[AllDigits];
            var digits = default(Digits);
            var upper = (char)(letter & ~0x20);
            var e = letter == upper ? 'E' : 'e';
            if (upper == 'F')
            {
                var decimals = precision < 0 ? DefaultDecimals : precision;
                FindDigits(bits, kind, int.MaxValue, decimals, text, ref digits);
                WriteFixed(ref output, text, digits, decimals);
            }
            else if (upper == 'E')
            {
                var decimals = precision < 0 ? DefaultExponentialDecimals : precision;
                FindDigits(bits, kind, decimals + 1, int.MaxValue, text, ref digits);
                WriteExponential(ref output, text, digits, decimals, e, leastExponentDigits: 3);
            }
            else
            {
                var isShortest = upper == 'R' || precision <= 0;
                if (isShortest)
                    FindShortest(bits, kind, text, ref digits);
                else
                    FindDigits(bits, kind, precision, int.MaxValue, text, ref digits);
                while (digits.Count > 0 && text[digits.Count - 1] == '0')
                    digits.Count--;
                if (digits.Count != 0 && (digits.Point > (isShortest ? kind.GeneralDigits : precision) || digits.Point < -3))
                    WriteExponential(ref output, text, digits, digits.Count - 1, e, leastExponentDigits: 2);
                else
                    WriteFixed(ref output, text, digits, digits.Count > digits.Point ? digits.Count - digits.Point : 0);
            }

            written = output.Fits ? output.Length : 0;
            return output.Fits;
        }

        private static bool TryReadFormat(ReadOnlySpan<char> format, out char letter, out int precision)
        {
            letter = 'G';
            precision = -1;
            if (format.Length == 0)
                return true;
            letter = format[0];
            if ((letter & ~0x20) is not ('G' or 'F' or 'E' or 'R'))
                return false;
            for (var i = 1; i < format.Length; i++)
            {
                if (format[i] < '0' || format[i] > '9')
                    return false;
                precision = (precision < 0 ? 0 : precision * 10) + format[i] - '0';
                if (precision > MostDigits)
                    return false;
            }

            return true;
        }

        // The fewest digits that are nearer to this number than to its neighbours. The value is r / s, and it is lowGap / s and highGap / s to the middle between it and
        // the one below and above; digits are made until what is left is within a gap.
        private static void FindShortest(ulong bits, in FloatKind kind, Span<char> text, ref Digits digits)
        {
            if (bits == 0)
                return;
            kind.Split(bits, out var mantissa, out var exponent);
            // The number below the first of a power of two is half as far away as the one above.
            var isFirst = mantissa == 1UL << kind.MantissaBits && bits >> kind.MantissaBits > 1;
            Span<uint> memory = stackalloc uint[4 * Words];
            var r = new WholeNumber(memory.Slice(0, Words), mantissa);
            var s = new WholeNumber(memory.Slice(Words, Words), 1);
            var lowGap = new WholeNumber(memory.Slice(2 * Words, Words), 1);
            var highGap = new WholeNumber(memory.Slice(3 * Words, Words), 1);
            r.ShiftLeft(isFirst ? 2 : 1);
            s.ShiftLeft(isFirst ? 2 : 1);
            if (isFirst)
                highGap.ShiftLeft(1);
            if (exponent >= 0)
            {
                r.ShiftLeft(exponent);
                lowGap.ShiftLeft(exponent);
                highGap.ShiftLeft(exponent);
            }
            else
            {
                s.ShiftLeft(-exponent);
            }

            var point = EstimatePoint(mantissa, exponent);
            if (point >= 0)
            {
                s.MultiplyByPowerOfTen(point);
            }
            else
            {
                r.MultiplyByPowerOfTen(-point);
                lowGap.MultiplyByPowerOfTen(-point);
                highGap.MultiplyByPowerOfTen(-point);
            }

            // What lies exactly in the middle is read as the even one, so it may be used for an even one.
            var isEven = (mantissa & 1) == 0;
            var sum = r.CompareSum(highGap, s);
            if (sum > 0 || (isEven && sum == 0))
                point++;
            else
                Times10(ref r, ref lowGap, ref highGap);

            digits.Point = point;
            while (true)
            {
                var digit = r.DivideToDigit(s);
                var low = r.CompareTo(lowGap);
                var high = r.CompareSum(highGap, s);
                var isLow = low < 0 || (isEven && low == 0);
                var isHigh = high > 0 || (isEven && high == 0);
                if (!isLow && !isHigh)
                {
                    text[digits.Count++] = (char)('0' + digit);
                    Times10(ref r, ref lowGap, ref highGap);
                    continue;
                }

                if (isLow && isHigh)
                {
                    var half = r.CompareSum(r, s);
                    isHigh = half > 0 || (half == 0 && (digit & 1) != 0);
                }

                text[digits.Count++] = (char)('0' + digit);
                if (isHigh)
                    RoundUp(text, ref digits);
                return;
            }
        }

        private static void Times10(ref WholeNumber r, ref WholeNumber lowGap, ref WholeNumber highGap)
        {
            r.Multiply(10);
            lowGap.Multiply(10);
            highGap.Multiply(10);
        }

        // The exact value rounded to `most` digits, or to `decimals` after the point, whichever is fewer; a half to the even digit.
        private static void FindDigits(ulong bits, in FloatKind kind, int most, int decimals, Span<char> text, ref Digits digits)
        {
            if (bits == 0)
                return;
            kind.Split(bits, out var mantissa, out var exponent);
            Span<uint> memory = stackalloc uint[2 * Words];
            var r = new WholeNumber(memory.Slice(0, Words), mantissa);
            var s = new WholeNumber(memory.Slice(Words, Words), 1);
            if (exponent >= 0)
                r.ShiftLeft(exponent);
            else
                s.ShiftLeft(-exponent);
            var point = EstimatePoint(mantissa, exponent);
            if (point >= 0)
                s.MultiplyByPowerOfTen(point);
            else
                r.MultiplyByPowerOfTen(-point);
            if (r.CompareTo(s) >= 0)
                point++;
            else
                r.Multiply(10);

            digits.Point = point;
            var count = most;
            if (decimals != int.MaxValue && point + decimals < count)
                count = point + decimals;
            // Before the first digit: with one place less it may still round up to a 1.
            if (count < 0)
                return;
            for (var i = 0; i < count && !r.IsZero; i++)
            {
                text[digits.Count++] = (char)('0' + r.DivideToDigit(s));
                r.Multiply(10);
            }

            if (r.IsZero)
                return;
            // r is ten times what is left of s, so a half is 5.
            var next = r.DivideToDigit(s);
            var isOdd = digits.Count > 0 && ((text[digits.Count - 1] - '0') & 1) != 0;
            if (next > 5 || (next == 5 && (isOdd || !r.IsZero)))
                RoundUp(text, ref digits);
        }

        private static void RoundUp(Span<char> text, ref Digits digits)
        {
            while (digits.Count > 0 && text[digits.Count - 1] == '9')
                digits.Count--;
            if (digits.Count == 0)
            {
                text[digits.Count++] = '1';
                digits.Point++;
                return;
            }

            text[digits.Count - 1]++;
        }

        // How many digits there are before the point (fewer than none for 0.0something), or one less. log10(2) is 78913 / 2^18 to within a millionth, enough for 2^-1100 to 2^1100.
        private static int EstimatePoint(ulong mantissa, int exponent)
        {
            var top = exponent - 1;
            for (; mantissa != 0; mantissa >>= 1)
                top++;
            return ((top * 78913) >> 18) + 1;
        }

        private static void WriteFixed(ref Output output, scoped ReadOnlySpan<char> text, in Digits digits, int decimals)
        {
            if (digits.Count == 0 || digits.Point <= 0)
                output.Add('0');
            else
                AddDigits(ref output, text, digits, 0, digits.Point);
            if (decimals == 0)
                return;
            output.Add('.');
            var from = digits.Count == 0 ? 0 : digits.Point;
            AddDigits(ref output, text, digits, from, from + decimals);
        }

        private static void WriteExponential(ref Output output, scoped ReadOnlySpan<char> text, in Digits digits, int decimals, char e, int leastExponentDigits)
        {
            AddDigits(ref output, text, digits, 0, 1);
            if (decimals != 0)
            {
                output.Add('.');
                AddDigits(ref output, text, digits, 1, 1 + decimals);
            }

            var exponent = digits.Count == 0 ? 0 : digits.Point - 1;
            output.Add(e);
            output.Add(exponent < 0 ? '-' : '+');
            if (exponent < 0)
                exponent = -exponent;
            if (leastExponentDigits > 2 || exponent >= 100)
                output.Add((char)('0' + exponent / 100));
            output.Add((char)('0' + exponent / 10 % 10));
            output.Add((char)('0' + exponent % 10));
        }

        // The digits in these places; a place without one is a 0.
        private static void AddDigits(ref Output output, scoped ReadOnlySpan<char> text, in Digits digits, int from, int to)
        {
            for (var i = from; i < to; i++)
                output.Add(i >= 0 && i < digits.Count ? text[i] : '0');
        }

        private ref struct Output
        {
            public Span<char> Text;
            public int Length;

            public readonly bool Fits => Length <= Text.Length;

            public void Add(char c)
            {
                if (Length < Text.Length)
                    Text[Length] = c;
                Length++;
            }

            public void Add(string text)
            {
                for (var i = 0; i < text.Length; i++)
                    Add(text[i]);
            }
        }
    }

    /// <summary>How the bits of a <c>float</c> or a <c>double</c> are laid out (IEEE 754).</summary>
    internal readonly struct FloatKind
    {
        public readonly int MantissaBits;
        public readonly int ExponentBits;

        /// <summary>From how many digits before the point on .NET writes an exponent when no format says how many.</summary>
        public readonly int GeneralDigits;

        private FloatKind(int mantissaBits, int exponentBits, int generalDigits)
        {
            MantissaBits = mantissaBits;
            ExponentBits = exponentBits;
            GeneralDigits = generalDigits;
        }

        public static FloatKind Single => new(23, 8, 9);

        public static FloatKind Double => new(52, 11, 17);

        public ulong SignBit => 1UL << (MantissaBits + ExponentBits);

        public ulong InfinityBits => ((1UL << ExponentBits) - 1) << MantissaBits;

        /// <summary>The exponent of the smallest number, and of the last bit of all that are as small.</summary>
        public int LeastExponent => 2 - (1 << (ExponentBits - 1)) - MantissaBits;

        /// <summary>A finite number as <paramref name="mantissa"/> * 2^<paramref name="exponent"/>.</summary>
        public void Split(ulong bits, out ulong mantissa, out int exponent)
        {
            mantissa = bits & ((1UL << MantissaBits) - 1);
            var biased = (int)(bits >> MantissaBits);
            if (biased != 0)
                mantissa |= 1UL << MantissaBits;
            else
                biased = 1;
            exponent = LeastExponent + biased - 1;
        }
    }
}
