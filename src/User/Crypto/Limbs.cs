#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>
    /// Unsigned integers as little-endian 32-bit limbs (#51): what the field elements and scalars of the curves and the numbers of RSA (#93) are made
    /// of. Those that are used together have as many limbs as each other. Plain helpers, no secrets: a verifier only handles public values.
    /// </summary>
    internal static class Limbs
    {
        public const int LimbBytes = 4;

        /// <summary>Big-endian bytes, a multiple of 4, as limbs.</summary>
        public static uint[] FromBigEndian(ReadOnlySpan<byte> bytes)
        {
            var value = new uint[bytes.Length / LimbBytes];
            for (var i = 0; i < value.Length; i++)
            {
                var at = bytes.Length - 4 * (i + 1);
                value[i] = (uint)bytes[at] << 24 | (uint)bytes[at + 1] << 16 | (uint)bytes[at + 2] << 8 | bytes[at + 3];
            }

            return value;
        }

        public static void ToBigEndian(uint[] value, Span<byte> bytes)
        {
            for (var i = 0; i < value.Length; i++)
            {
                var at = bytes.Length - 4 * (i + 1);
                bytes[at] = (byte)(value[i] >> 24);
                bytes[at + 1] = (byte)(value[i] >> 16);
                bytes[at + 2] = (byte)(value[i] >> 8);
                bytes[at + 3] = (byte)value[i];
            }
        }

        public static uint[] Copy(uint[] value)
        {
            var copy = new uint[value.Length];
            for (var i = 0; i < copy.Length; i++)
                copy[i] = value[i];
            return copy;
        }

        public static bool IsZero(uint[] value)
        {
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] != 0)
                    return false;
            }

            return true;
        }

        /// <summary>-1, 0 or 1 as <paramref name="a"/> is below, equal to or above <paramref name="b"/>.</summary>
        public static int Compare(uint[] a, uint[] b)
        {
            for (var i = a.Length - 1; i >= 0; i--)
            {
                if (a[i] != b[i])
                    return a[i] < b[i] ? -1 : 1;
            }

            return 0;
        }

        /// <summary><paramref name="result"/> = a + b; the carry out.</summary>
        public static uint Add(uint[] a, uint[] b, uint[] result)
        {
            ulong carry = 0;
            for (var i = 0; i < a.Length; i++)
            {
                var sum = (ulong)a[i] + b[i] + carry;
                result[i] = (uint)sum;
                carry = sum >> 32;
            }

            return (uint)carry;
        }

        /// <summary><paramref name="result"/> = a - b; the borrow out.</summary>
        public static uint Subtract(uint[] a, uint[] b, uint[] result)
        {
            long borrow = 0;
            for (var i = 0; i < a.Length; i++)
            {
                var difference = (long)a[i] - b[i] - borrow;
                result[i] = (uint)difference;
                borrow = difference < 0 ? 1 : 0;
            }

            return (uint)borrow;
        }

        public static bool Bit(uint[] value, int index) => ((value[index / 32] >> (index % 32)) & 1) != 0;
    }

    /// <summary>
    /// Arithmetic modulo an odd number in Montgomery form (#51; Koç, Acar and Kaliski, "Analyzing and comparing
    /// Montgomery multiplication algorithms", CIOS): a curve's field prime and its group order, or the modulus of RSA. An
    /// element x is held as xR mod m, where R is the first power of two past the limbs.
    /// </summary>
    internal sealed class MontgomeryField
    {
        private readonly uint[] _modulus;
        private readonly uint _inverse;          // -m^-1 mod 2^32
        private readonly uint[] _rSquared;       // R^2 mod m

        public MontgomeryField(uint[] modulus)
        {
            _modulus = modulus;

            // m0^-1 mod 2^32 by Newton's iteration (each step doubles the correct bits), then negated.
            var inverse = 1u;
            for (var i = 0; i < 5; i++)
                inverse *= 2 - modulus[0] * inverse;
            _inverse = 0u - inverse;

            // R^2 mod m by doubling 1 that many times.
            var value = new uint[modulus.Length];
            value[0] = 1;
            for (var i = 0; i < 2 * 32 * modulus.Length; i++)
                Add(value, value, value);
            _rSquared = value;
        }

        public uint[] Modulus => _modulus;

        /// <summary>The Montgomery form of an integer below the modulus.</summary>
        public uint[] ToMontgomery(uint[] value) => Multiply(value, _rSquared);

        public uint[] FromMontgomery(uint[] value)
        {
            return Multiply(value, One());
        }

        /// <summary>a·b·R^-1 mod m, for a and b below the modulus.</summary>
        public uint[] Multiply(uint[] a, uint[] b)
        {
            var s = _modulus.Length;
            var t = new uint[s + 2];
            for (var i = 0; i < s; i++)
            {
                ulong carry = 0;
                for (var j = 0; j < s; j++)
                {
                    var sum = t[j] + (ulong)a[j] * b[i] + carry;
                    t[j] = (uint)sum;
                    carry = sum >> 32;
                }

                var top = t[s] + carry;
                t[s] = (uint)top;
                t[s + 1] = (uint)(top >> 32);

                var factor = t[0] * _inverse;
                var first = t[0] + (ulong)factor * _modulus[0];
                carry = first >> 32;
                for (var j = 1; j < s; j++)
                {
                    var sum = t[j] + (ulong)factor * _modulus[j] + carry;
                    t[j - 1] = (uint)sum;
                    carry = sum >> 32;
                }

                top = t[s] + carry;
                t[s - 1] = (uint)top;
                t[s] = t[s + 1] + (uint)(top >> 32);
            }

            var result = new uint[_modulus.Length];
            for (var i = 0; i < s; i++)
                result[i] = t[i];
            if (t[s] != 0 || Limbs.Compare(result, _modulus) >= 0)
                Limbs.Subtract(result, _modulus, result);
            return result;
        }

        public uint[] Square(uint[] a) => Multiply(a, a);

        /// <summary><paramref name="result"/> = a + b mod m, for a and b below the modulus.</summary>
        public void Add(uint[] a, uint[] b, uint[] result)
        {
            var carry = Limbs.Add(a, b, result);
            if (carry != 0 || Limbs.Compare(result, _modulus) >= 0)
                Limbs.Subtract(result, _modulus, result);
        }

        public uint[] Add(uint[] a, uint[] b)
        {
            var result = new uint[_modulus.Length];
            Add(a, b, result);
            return result;
        }

        public uint[] Subtract(uint[] a, uint[] b)
        {
            var result = new uint[_modulus.Length];
            if (Limbs.Subtract(a, b, result) != 0)
                Limbs.Add(result, _modulus, result);
            return result;
        }

        /// <summary>a^<paramref name="exponent"/>, all in Montgomery form; for a small exponent, as RSA's public ones are.</summary>
        public uint[] Power(uint[] a, uint exponent)
        {
            var result = ToMontgomery(One());
            for (var bit = 31; bit >= 0; bit--)
            {
                result = Square(result);
                if (((exponent >> bit) & 1) != 0)
                    result = Multiply(result, a);
            }

            return result;
        }

        /// <summary>The inverse of a non-zero Montgomery-form element, in Montgomery form: a^(m-2), m prime.</summary>
        public uint[] Invert(uint[] a)
        {
            var exponent = Limbs.Copy(_modulus);
            var two = new uint[_modulus.Length];
            two[0] = 2;
            Limbs.Subtract(exponent, two, exponent);
            var result = ToMontgomery(One());
            for (var bit = (32 * _modulus.Length) - 1; bit >= 0; bit--)
            {
                result = Square(result);
                if (Limbs.Bit(exponent, bit))
                    result = Multiply(result, a);
            }

            return result;
        }

        private uint[] One()
        {
            var one = new uint[_modulus.Length];
            one[0] = 1;
            return one;
        }
    }
}
