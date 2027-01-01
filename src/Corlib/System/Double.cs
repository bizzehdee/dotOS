using System.Globalization;
using System.Runtime.CompilerServices;
using Internal.Runtime.CompilerHelpers;
using Internal.Runtime.Text;

namespace System
{
    public struct Double : IEquatable<double>, IComparable<double>, ISpanFormattable
    {
        public const double MinValue = -1.7976931348623157E+308;
        public const double MaxValue = 1.7976931348623157E+308;

        /// <summary>The smallest number above 0.</summary>
        public const double Epsilon = 4.9406564584124654E-324;

        public const double NaN = 0.0 / 0.0;
        public const double PositiveInfinity = 1.0 / 0.0;
        public const double NegativeInfinity = -1.0 / 0.0;
        public const double NegativeZero = -0.0;

        private const ulong SignBit = 0x8000_0000_0000_0000;
        private const ulong InfinityBits = 0x7FF0_0000_0000_0000;

        public static bool IsNaN(double value) => (Bits(value) & ~SignBit) > InfinityBits;

        public static bool IsInfinity(double value) => (Bits(value) & ~SignBit) == InfinityBits;

        public static bool IsPositiveInfinity(double value) => Bits(value) == InfinityBits;

        public static bool IsNegativeInfinity(double value) => Bits(value) == (SignBit | InfinityBits);

        public static bool IsFinite(double value) => (Bits(value) & ~SignBit) < InfinityBits;

        /// <summary>Whether its sign is a minus, which -0 and a NaN can have too.</summary>
        public static bool IsNegative(double value) => (Bits(value) & SignBit) != 0;

        /// <summary>Unlike <c>==</c>, a NaN equals every NaN, so that it can be found again.</summary>
        public bool Equals(double obj) => this == obj || (IsNaN(this) && IsNaN(obj));

        public override bool Equals(object obj) => obj is double other && Equals(other);

        // What is equal has the same: 0 and -0, and every NaN.
        public override int GetHashCode()
        {
            var bits = Bits(this);
            if (this == 0)
                bits = 0;
            else if (IsNaN(this))
                bits = InfinityBits + 1;
            return (int)bits ^ (int)(bits >> 32);
        }

        /// <summary>A NaN comes before every number.</summary>
        public int CompareTo(double value)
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
            FloatFormatting.TryFormat(Bits(this), FloatKind.Double, format, destination, out charsWritten);

        public static double Parse(string s) => Parse(Number.TextOf(s));

        public static double Parse(ReadOnlySpan<char> s)
        {
            if (!TryParse(s, out var result))
                FailFast.Because(ExceptionKind.Format, "double.Parse: not a number");
            return result;
        }

        public static bool TryParse(string s, out double result) => TryParse(s.AsSpan(), out result);

        public static bool TryParse(ReadOnlySpan<char> s, out double result)
        {
            var isNumber = FloatParsing.TryParse(s, FloatKind.Double, out var bits);
            result = Unsafe.As<ulong, double>(ref bits);
            return isNumber;
        }

        internal static ulong Bits(double value) => Unsafe.As<double, ulong>(ref value);
    }
}
