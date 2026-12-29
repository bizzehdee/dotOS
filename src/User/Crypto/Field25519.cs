#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>
    /// Numbers modulo 2^255 - 19 (RFC 7748, RFC 8032, #93) as 16 digits of 16 bits in longs, which leaves room to add before anything is carried. Every operation
    /// does the same steps whatever the numbers are.
    /// </summary>
    internal static class Field25519
    {
        public const int Bytes = 32;

        private const int Digits = 16;
        private const int DigitBits = 16;
        private const int Fold = 38;                        // 2^256 is twice 19

        public static long[] New(long value = 0)
        {
            var made = new long[Digits];
            made[0] = value;
            return made;
        }

        /// <summary>The number in little-endian bytes, without the highest bit.</summary>
        public static long[] Read(ReadOnlySpan<byte> bytes)
        {
            var made = new long[Digits];
            for (var i = 0; i < Digits; i++)
                made[i] = bytes[2 * i] | (long)bytes[(2 * i) + 1] << 8;
            made[Digits - 1] &= 0x7FFF;
            return made;
        }

        /// <summary>The one below the prime.</summary>
        public static void Write(long[] value, Span<byte> bytes)
        {
            var t = new long[Digits];
            var less = new long[Digits];
            Copy(value, t);
            for (var i = 0; i < 3; i++)
                Carry(t);
            // Below 2^256 now: the prime comes off twice at the most.
            for (var i = 0; i < 2; i++)
            {
                less[0] = t[0] - 0xFFED;
                for (var j = 1; j < Digits - 1; j++)
                {
                    less[j] = t[j] - 0xFFFF - ((less[j - 1] >> DigitBits) & 1);
                    less[j - 1] &= 0xFFFF;
                }

                less[Digits - 1] = t[Digits - 1] - 0x7FFF - ((less[Digits - 2] >> DigitBits) & 1);
                var isNegative = (less[Digits - 1] >> DigitBits) & 1;
                less[Digits - 2] &= 0xFFFF;
                Swap(t, less, 1 - isNegative);
            }

            for (var i = 0; i < Digits; i++)
            {
                bytes[2 * i] = (byte)t[i];
                bytes[(2 * i) + 1] = (byte)(t[i] >> 8);
            }

            Clear(t);
            Clear(less);
        }

        public static void Copy(long[] from, long[] to)
        {
            for (var i = 0; i < Digits; i++)
                to[i] = from[i];
        }

        public static void Clear(long[] value) => Array.Clear(value, 0, Digits);

        /// <summary>Changes the two for each other when <paramref name="bit"/> is 1, without showing whether it is.</summary>
        public static void Swap(long[] a, long[] b, long bit)
        {
            var mask = -bit;
            for (var i = 0; i < Digits; i++)
            {
                var difference = mask & (a[i] ^ b[i]);
                a[i] ^= difference;
                b[i] ^= difference;
            }
        }

        public static void Add(long[] a, long[] b, long[] result)
        {
            for (var i = 0; i < Digits; i++)
                result[i] = a[i] + b[i];
        }

        public static void Subtract(long[] a, long[] b, long[] result)
        {
            for (var i = 0; i < Digits; i++)
                result[i] = a[i] - b[i];
        }

        /// <param name="work">31 digits, for the product.</param>
        public static void Multiply(long[] a, long[] b, long[] result, long[] work)
        {
            Array.Clear(work, 0, work.Length);
            for (var i = 0; i < Digits; i++)
            {
                var digit = a[i];
                for (var j = 0; j < Digits; j++)
                    work[i + j] += digit * b[j];
            }

            for (var i = 0; i < Digits - 1; i++)
                work[i] += Fold * work[i + Digits];
            for (var i = 0; i < Digits; i++)
                result[i] = work[i];
            Carry(result);
            Carry(result);
        }

        public static long[] NewWork() => new long[(2 * Digits) - 1];

        /// <summary>a^(2^255 - 21), which is 1/a, or 0 for 0.</summary>
        public static void Invert(long[] a, long[] result, long[] work) => Power(a, result, work, 254, 0b01011);

        /// <summary>a^(2^252 - 3), with which a square root is found.</summary>
        public static void PowerForRoot(long[] a, long[] result, long[] work) => Power(a, result, work, 251, 0b11101);

        // All bits of the exponent are 1 from the top down but some of the lowest five.
        private static void Power(long[] a, long[] result, long[] work, int topBit, int lowest)
        {
            var c = new long[Digits];
            Copy(a, c);
            for (var bit = topBit - 1; bit >= 0; bit--)
            {
                Multiply(c, c, c, work);
                if (bit >= 5 || ((lowest >> bit) & 1) != 0)
                    Multiply(c, a, c, work);
            }

            Copy(c, result);
            Clear(c);
        }

        private static void Carry(long[] value)
        {
            for (var i = 0; i < Digits; i++)
            {
                var carry = value[i] >> DigitBits;          // it keeps the sign
                value[i] -= carry << DigitBits;
                if (i < Digits - 1)
                    value[i + 1] += carry;
                else
                    value[0] += Fold * carry;
            }
        }
    }
}
