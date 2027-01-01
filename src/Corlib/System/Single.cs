using System.Globalization;
using System.Runtime.CompilerServices;
using Internal.Runtime.CompilerHelpers;
using Internal.Runtime.Text;

namespace System
{
    public struct Single : IEquatable<float>, IComparable<float>, ISpanFormattable
    {
        public const float MinValue = -3.40282346638528859e+38f;
        public const float MaxValue = 3.40282346638528859e+38f;

        /// <summary>The smallest number above 0.</summary>
        public const float Epsilon = 1.4e-45f;

        public const float NaN = 0.0f / 0.0f;
        public const float PositiveInfinity = 1.0f / 0.0f;
        public const float NegativeInfinity = -1.0f / 0.0f;
        public const float NegativeZero = -0.0f;

        private const uint SignBit = 0x8000_0000;
        private const uint InfinityBits = 0x7F80_0000;

        public static bool IsNaN(float value) => (Bits(value) & ~SignBit) > InfinityBits;

        public static bool IsInfinity(float value) => (Bits(value) & ~SignBit) == InfinityBits;

        public static bool IsPositiveInfinity(float value) => Bits(value) == InfinityBits;

        public static bool IsNegativeInfinity(float value) => Bits(value) == (SignBit | InfinityBits);

        public static bool IsFinite(float value) => (Bits(value) & ~SignBit) < InfinityBits;

        /// <summary>Whether its sign is a minus, which -0 and a NaN can have too.</summary>
        public static bool IsNegative(float value) => (Bits(value) & SignBit) != 0;

        /// <summary>Unlike <c>==</c>, a NaN equals every NaN, so that it can be found again.</summary>
        public bool Equals(float obj) => this == obj || (IsNaN(this) && IsNaN(obj));

        public override bool Equals(object obj) => obj is float other && Equals(other);

        // What is equal has the same: 0 and -0, and every NaN.
        public override int GetHashCode()
        {
            var bits = Bits(this);
            if (this == 0)
                bits = 0;
            else if (IsNaN(this))
                bits = InfinityBits + 1;
            return (int)bits;
        }

        /// <summary>A NaN comes before every number.</summary>
        public int CompareTo(float value)
        {
            if (this < value)
                return -1;
            if (this > value)
                return 1;
            if (this == value)
                return 0;
            return IsNaN(this) ? (IsNaN(value) ? 0 : -1) : 1;
        }

        public override string ToString() => Number.Format(this, default);

        public string ToString(string format) => Number.Format(this, format);

        public string ToString(string format, IFormatProvider provider) => Number.Format(this, format);

        public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default, IFormatProvider provider = null) =>
            FloatFormatting.TryFormat(Bits(this), FloatKind.Single, format, destination, out charsWritten);

        public static float Parse(string s) => Parse(Number.TextOf(s));

        public static float Parse(ReadOnlySpan<char> s)
        {
            if (!TryParse(s, out var result))
                FailFast.Because(ExceptionKind.Format, "float.Parse: not a number");
            return result;
        }

        public static bool TryParse(string s, out float result) => TryParse(s.AsSpan(), out result);

        public static bool TryParse(ReadOnlySpan<char> s, out float result)
        {
            var isNumber = FloatParsing.TryParse(s, FloatKind.Single, out var bits);
            var narrow = (uint)bits;
            result = Unsafe.As<uint, float>(ref narrow);
            return isNumber;
        }

        internal static uint Bits(float value) => Unsafe.As<float, uint>(ref value);
    }
}
