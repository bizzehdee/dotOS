using System.Globalization;
using Internal.Runtime.CompilerHelpers;
using Internal.Runtime.Text;

namespace System
{
    // The primitive types ILC and the C# compiler know by name. They hold no fields: ILC lays them out by their element
    // type. Their members (#44) are the BCL's, invariant culture only; formatting and parsing are NumberFormatting's.

    public struct SByte : IEquatable<sbyte>, IComparable<sbyte>, ISpanFormattable
    {
        public const sbyte MinValue = -128;
        public const sbyte MaxValue = 127;

        public bool Equals(sbyte obj) => this == obj;

        public override bool Equals(object obj) => obj is sbyte other && this == other;

        public override int GetHashCode() => (int)this;

        public int CompareTo(sbyte value) => this < value ? -1 : this > value ? 1 : 0;

        public override string ToString() => Number.Format(this, default);

        public string ToString(string format) => Number.Format(this, format);

        public string ToString(string format, IFormatProvider provider) => Number.Format(this, format);

        public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default, IFormatProvider provider = null)
        {
            charsWritten = 0;
            return NumberFormatting.TryReadFormat(format, out var kind, out var digits) && NumberFormatting.TryFormatSigned(this, 8, kind, digits, destination, out charsWritten);
        }

        public static sbyte Parse(string s) => Parse(s.AsSpan(), NumberStyles.Integer);

        public static sbyte Parse(string s, NumberStyles style) => Parse(s.AsSpan(), style);

        public static sbyte Parse(ReadOnlySpan<char> s, NumberStyles style = NumberStyles.Integer)
        {
            if (!TryParse(s, style, null, out var result))
                FailFast.Because("sbyte.Parse: not a number in range");
            return result;
        }

        public static bool TryParse(string s, out sbyte result) => TryParse(s.AsSpan(), NumberStyles.Integer, null, out result);

        public static bool TryParse(ReadOnlySpan<char> s, out sbyte result) => TryParse(s, NumberStyles.Integer, null, out result);

        public static bool TryParse(string s, NumberStyles style, IFormatProvider provider, out sbyte result) => TryParse(s.AsSpan(), style, provider, out result);

        public static bool TryParse(ReadOnlySpan<char> s, NumberStyles style, IFormatProvider provider, out sbyte result)
        {
            var hex = (style & NumberStyles.AllowHexSpecifier) != 0;
            if (!NumberFormatting.TryParseSigned(s, hex, 8, MinValue, MaxValue, out var value))
            {
                result = 0;
                return false;
            }

            result = (sbyte)value;
            return true;
        }
    }

    public struct Byte : IEquatable<byte>, IComparable<byte>, ISpanFormattable
    {
        public const byte MinValue = 0;
        public const byte MaxValue = 255;

        public bool Equals(byte obj) => this == obj;

        public override bool Equals(object obj) => obj is byte other && this == other;

        public override int GetHashCode() => (int)this;

        public int CompareTo(byte value) => this < value ? -1 : this > value ? 1 : 0;

        public override string ToString() => Number.Format(this, default);

        public string ToString(string format) => Number.Format(this, format);

        public string ToString(string format, IFormatProvider provider) => Number.Format(this, format);

        public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default, IFormatProvider provider = null)
        {
            charsWritten = 0;
            return NumberFormatting.TryReadFormat(format, out var kind, out var digits) && NumberFormatting.TryFormat(this, false, kind, digits, destination, out charsWritten);
        }

        public static byte Parse(string s) => Parse(s.AsSpan(), NumberStyles.Integer);

        public static byte Parse(string s, NumberStyles style) => Parse(s.AsSpan(), style);

        public static byte Parse(ReadOnlySpan<char> s, NumberStyles style = NumberStyles.Integer)
        {
            if (!TryParse(s, style, null, out var result))
                FailFast.Because("byte.Parse: not a number in range");
            return result;
        }

        public static bool TryParse(string s, out byte result) => TryParse(s.AsSpan(), NumberStyles.Integer, null, out result);

        public static bool TryParse(ReadOnlySpan<char> s, out byte result) => TryParse(s, NumberStyles.Integer, null, out result);

        public static bool TryParse(string s, NumberStyles style, IFormatProvider provider, out byte result) => TryParse(s.AsSpan(), style, provider, out result);

        public static bool TryParse(ReadOnlySpan<char> s, NumberStyles style, IFormatProvider provider, out byte result)
        {
            var hex = (style & NumberStyles.AllowHexSpecifier) != 0;
            if (!NumberFormatting.TryParseUnsigned(s, hex, MaxValue, out var value))
            {
                result = 0;
                return false;
            }

            result = (byte)value;
            return true;
        }
    }

    public struct Int16 : IEquatable<short>, IComparable<short>, ISpanFormattable
    {
        public const short MinValue = -32768;
        public const short MaxValue = 32767;

        public bool Equals(short obj) => this == obj;

        public override bool Equals(object obj) => obj is short other && this == other;

        public override int GetHashCode() => (int)this;

        public int CompareTo(short value) => this < value ? -1 : this > value ? 1 : 0;

        public override string ToString() => Number.Format(this, default);

        public string ToString(string format) => Number.Format(this, format);

        public string ToString(string format, IFormatProvider provider) => Number.Format(this, format);

        public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default, IFormatProvider provider = null)
        {
            charsWritten = 0;
            return NumberFormatting.TryReadFormat(format, out var kind, out var digits) && NumberFormatting.TryFormatSigned(this, 16, kind, digits, destination, out charsWritten);
        }

        public static short Parse(string s) => Parse(s.AsSpan(), NumberStyles.Integer);

        public static short Parse(string s, NumberStyles style) => Parse(s.AsSpan(), style);

        public static short Parse(ReadOnlySpan<char> s, NumberStyles style = NumberStyles.Integer)
        {
            if (!TryParse(s, style, null, out var result))
                FailFast.Because("short.Parse: not a number in range");
            return result;
        }

        public static bool TryParse(string s, out short result) => TryParse(s.AsSpan(), NumberStyles.Integer, null, out result);

        public static bool TryParse(ReadOnlySpan<char> s, out short result) => TryParse(s, NumberStyles.Integer, null, out result);

        public static bool TryParse(string s, NumberStyles style, IFormatProvider provider, out short result) => TryParse(s.AsSpan(), style, provider, out result);

        public static bool TryParse(ReadOnlySpan<char> s, NumberStyles style, IFormatProvider provider, out short result)
        {
            var hex = (style & NumberStyles.AllowHexSpecifier) != 0;
            if (!NumberFormatting.TryParseSigned(s, hex, 16, MinValue, MaxValue, out var value))
            {
                result = 0;
                return false;
            }

            result = (short)value;
            return true;
        }
    }

    public struct UInt16 : IEquatable<ushort>, IComparable<ushort>, ISpanFormattable
    {
        public const ushort MinValue = 0;
        public const ushort MaxValue = 65535;

        public bool Equals(ushort obj) => this == obj;

        public override bool Equals(object obj) => obj is ushort other && this == other;

        public override int GetHashCode() => (int)this;

        public int CompareTo(ushort value) => this < value ? -1 : this > value ? 1 : 0;

        public override string ToString() => Number.Format(this, default);

        public string ToString(string format) => Number.Format(this, format);

        public string ToString(string format, IFormatProvider provider) => Number.Format(this, format);

        public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default, IFormatProvider provider = null)
        {
            charsWritten = 0;
            return NumberFormatting.TryReadFormat(format, out var kind, out var digits) && NumberFormatting.TryFormat(this, false, kind, digits, destination, out charsWritten);
        }

        public static ushort Parse(string s) => Parse(s.AsSpan(), NumberStyles.Integer);

        public static ushort Parse(string s, NumberStyles style) => Parse(s.AsSpan(), style);

        public static ushort Parse(ReadOnlySpan<char> s, NumberStyles style = NumberStyles.Integer)
        {
            if (!TryParse(s, style, null, out var result))
                FailFast.Because("ushort.Parse: not a number in range");
            return result;
        }

        public static bool TryParse(string s, out ushort result) => TryParse(s.AsSpan(), NumberStyles.Integer, null, out result);

        public static bool TryParse(ReadOnlySpan<char> s, out ushort result) => TryParse(s, NumberStyles.Integer, null, out result);

        public static bool TryParse(string s, NumberStyles style, IFormatProvider provider, out ushort result) => TryParse(s.AsSpan(), style, provider, out result);

        public static bool TryParse(ReadOnlySpan<char> s, NumberStyles style, IFormatProvider provider, out ushort result)
        {
            var hex = (style & NumberStyles.AllowHexSpecifier) != 0;
            if (!NumberFormatting.TryParseUnsigned(s, hex, MaxValue, out var value))
            {
                result = 0;
                return false;
            }

            result = (ushort)value;
            return true;
        }
    }

    public struct Int32 : IEquatable<int>, IComparable<int>, ISpanFormattable
    {
        public const int MinValue = -2147483647 - 1;
        public const int MaxValue = 2147483647;

        public bool Equals(int obj) => this == obj;

        public override bool Equals(object obj) => obj is int other && this == other;

        public override int GetHashCode() => this;

        public int CompareTo(int value) => this < value ? -1 : this > value ? 1 : 0;

        public override string ToString() => Number.Format(this, default);

        public string ToString(string format) => Number.Format(this, format);

        public string ToString(string format, IFormatProvider provider) => Number.Format(this, format);

        public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default, IFormatProvider provider = null)
        {
            charsWritten = 0;
            return NumberFormatting.TryReadFormat(format, out var kind, out var digits) && NumberFormatting.TryFormatSigned(this, 32, kind, digits, destination, out charsWritten);
        }

        public static int Parse(string s) => Parse(s.AsSpan(), NumberStyles.Integer);

        public static int Parse(string s, NumberStyles style) => Parse(s.AsSpan(), style);

        public static int Parse(ReadOnlySpan<char> s, NumberStyles style = NumberStyles.Integer)
        {
            if (!TryParse(s, style, null, out var result))
                FailFast.Because("int.Parse: not a number in range");
            return result;
        }

        public static bool TryParse(string s, out int result) => TryParse(s.AsSpan(), NumberStyles.Integer, null, out result);

        public static bool TryParse(ReadOnlySpan<char> s, out int result) => TryParse(s, NumberStyles.Integer, null, out result);

        public static bool TryParse(string s, NumberStyles style, IFormatProvider provider, out int result) => TryParse(s.AsSpan(), style, provider, out result);

        public static bool TryParse(ReadOnlySpan<char> s, NumberStyles style, IFormatProvider provider, out int result)
        {
            var hex = (style & NumberStyles.AllowHexSpecifier) != 0;
            if (!NumberFormatting.TryParseSigned(s, hex, 32, MinValue, MaxValue, out var value))
            {
                result = 0;
                return false;
            }

            result = (int)value;
            return true;
        }
    }

    public struct UInt32 : IEquatable<uint>, IComparable<uint>, ISpanFormattable
    {
        public const uint MinValue = 0;
        public const uint MaxValue = 4294967295U;

        public bool Equals(uint obj) => this == obj;

        public override bool Equals(object obj) => obj is uint other && this == other;

        public override int GetHashCode() => (int)this;

        public int CompareTo(uint value) => this < value ? -1 : this > value ? 1 : 0;

        public override string ToString() => Number.Format(this, default);

        public string ToString(string format) => Number.Format(this, format);

        public string ToString(string format, IFormatProvider provider) => Number.Format(this, format);

        public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default, IFormatProvider provider = null)
        {
            charsWritten = 0;
            return NumberFormatting.TryReadFormat(format, out var kind, out var digits) && NumberFormatting.TryFormat(this, false, kind, digits, destination, out charsWritten);
        }

        public static uint Parse(string s) => Parse(s.AsSpan(), NumberStyles.Integer);

        public static uint Parse(string s, NumberStyles style) => Parse(s.AsSpan(), style);

        public static uint Parse(ReadOnlySpan<char> s, NumberStyles style = NumberStyles.Integer)
        {
            if (!TryParse(s, style, null, out var result))
                FailFast.Because("uint.Parse: not a number in range");
            return result;
        }

        public static bool TryParse(string s, out uint result) => TryParse(s.AsSpan(), NumberStyles.Integer, null, out result);

        public static bool TryParse(ReadOnlySpan<char> s, out uint result) => TryParse(s, NumberStyles.Integer, null, out result);

        public static bool TryParse(string s, NumberStyles style, IFormatProvider provider, out uint result) => TryParse(s.AsSpan(), style, provider, out result);

        public static bool TryParse(ReadOnlySpan<char> s, NumberStyles style, IFormatProvider provider, out uint result)
        {
            var hex = (style & NumberStyles.AllowHexSpecifier) != 0;
            if (!NumberFormatting.TryParseUnsigned(s, hex, MaxValue, out var value))
            {
                result = 0;
                return false;
            }

            result = (uint)value;
            return true;
        }
    }

    public struct Int64 : IEquatable<long>, IComparable<long>, ISpanFormattable
    {
        public const long MinValue = -9223372036854775807L - 1;
        public const long MaxValue = 9223372036854775807L;

        public bool Equals(long obj) => this == obj;

        public override bool Equals(object obj) => obj is long other && this == other;

        public override int GetHashCode() => (int)this ^ (int)(this >> 32);

        public int CompareTo(long value) => this < value ? -1 : this > value ? 1 : 0;

        public override string ToString() => Number.Format(this, default);

        public string ToString(string format) => Number.Format(this, format);

        public string ToString(string format, IFormatProvider provider) => Number.Format(this, format);

        public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default, IFormatProvider provider = null)
        {
            charsWritten = 0;
            return NumberFormatting.TryReadFormat(format, out var kind, out var digits) && NumberFormatting.TryFormatSigned(this, 64, kind, digits, destination, out charsWritten);
        }

        public static long Parse(string s) => Parse(s.AsSpan(), NumberStyles.Integer);

        public static long Parse(string s, NumberStyles style) => Parse(s.AsSpan(), style);

        public static long Parse(ReadOnlySpan<char> s, NumberStyles style = NumberStyles.Integer)
        {
            if (!TryParse(s, style, null, out var result))
                FailFast.Because("long.Parse: not a number in range");
            return result;
        }

        public static bool TryParse(string s, out long result) => TryParse(s.AsSpan(), NumberStyles.Integer, null, out result);

        public static bool TryParse(ReadOnlySpan<char> s, out long result) => TryParse(s, NumberStyles.Integer, null, out result);

        public static bool TryParse(string s, NumberStyles style, IFormatProvider provider, out long result) => TryParse(s.AsSpan(), style, provider, out result);

        public static bool TryParse(ReadOnlySpan<char> s, NumberStyles style, IFormatProvider provider, out long result)
        {
            var hex = (style & NumberStyles.AllowHexSpecifier) != 0;
            if (!NumberFormatting.TryParseSigned(s, hex, 64, MinValue, MaxValue, out var value))
            {
                result = 0;
                return false;
            }

            result = (long)value;
            return true;
        }
    }

    public struct UInt64 : IEquatable<ulong>, IComparable<ulong>, ISpanFormattable
    {
        public const ulong MinValue = 0;
        public const ulong MaxValue = 18446744073709551615UL;

        public bool Equals(ulong obj) => this == obj;

        public override bool Equals(object obj) => obj is ulong other && this == other;

        public override int GetHashCode() => (int)this ^ (int)(this >> 32);

        public int CompareTo(ulong value) => this < value ? -1 : this > value ? 1 : 0;

        public override string ToString() => Number.Format(this, default);

        public string ToString(string format) => Number.Format(this, format);

        public string ToString(string format, IFormatProvider provider) => Number.Format(this, format);

        public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default, IFormatProvider provider = null)
        {
            charsWritten = 0;
            return NumberFormatting.TryReadFormat(format, out var kind, out var digits) && NumberFormatting.TryFormat(this, false, kind, digits, destination, out charsWritten);
        }

        public static ulong Parse(string s) => Parse(s.AsSpan(), NumberStyles.Integer);

        public static ulong Parse(string s, NumberStyles style) => Parse(s.AsSpan(), style);

        public static ulong Parse(ReadOnlySpan<char> s, NumberStyles style = NumberStyles.Integer)
        {
            if (!TryParse(s, style, null, out var result))
                FailFast.Because("ulong.Parse: not a number in range");
            return result;
        }

        public static bool TryParse(string s, out ulong result) => TryParse(s.AsSpan(), NumberStyles.Integer, null, out result);

        public static bool TryParse(ReadOnlySpan<char> s, out ulong result) => TryParse(s, NumberStyles.Integer, null, out result);

        public static bool TryParse(string s, NumberStyles style, IFormatProvider provider, out ulong result) => TryParse(s.AsSpan(), style, provider, out result);

        public static bool TryParse(ReadOnlySpan<char> s, NumberStyles style, IFormatProvider provider, out ulong result)
        {
            var hex = (style & NumberStyles.AllowHexSpecifier) != 0;
            if (!NumberFormatting.TryParseUnsigned(s, hex, MaxValue, out var value))
            {
                result = 0;
                return false;
            }

            result = (ulong)value;
            return true;
        }
    }

    public struct Boolean : IEquatable<bool>, IComparable<bool>
    {
        public static readonly string TrueString = "True";
        public static readonly string FalseString = "False";

        public bool Equals(bool obj) => this == obj;

        public override bool Equals(object obj) => obj is bool other && this == other;

        public override int GetHashCode() => this ? 1 : 0;

        public int CompareTo(bool value) => this == value ? 0 : this ? 1 : -1;

        public override string ToString() => this ? "True" : "False";

        public bool TryFormat(Span<char> destination, out int charsWritten)
        {
            var text = ToString().AsSpan();
            charsWritten = text.TryCopyTo(destination) ? text.Length : 0;
            return charsWritten == text.Length;
        }

        public static bool Parse(string value)
        {
            if (!TryParse(value, out var result))
                FailFast.Because("bool.Parse: neither True nor False");
            return result;
        }

        public static bool TryParse(string value, out bool result) => TryParse(value.AsSpan(), out result);

        /// <summary>"True" or "False" in any case, with white space around, as .NET accepts.</summary>
        public static bool TryParse(ReadOnlySpan<char> value, out bool result)
        {
            value = value.Trim();
            result = value.Equals("True".AsSpan(), StringComparison.OrdinalIgnoreCase);
            return result || value.Equals("False".AsSpan(), StringComparison.OrdinalIgnoreCase);
        }
    }

    public struct Char : IEquatable<char>, IComparable<char>, ISpanFormattable
    {
        public const char MinValue = (char)0;
        public const char MaxValue = (char)0xFFFF;

        public bool Equals(char obj) => this == obj;

        public override bool Equals(object obj) => obj is char other && this == other;

        public override int GetHashCode() => this | (this << 16);

        public int CompareTo(char value) => this - value;

        public override string ToString() => new string(this, 1);

        public string ToString(string format, IFormatProvider provider) => ToString();

        public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default, IFormatProvider provider = null)
        {
            charsWritten = 0;
            if (destination.Length < 1)
                return false;
            destination[0] = this;
            charsWritten = 1;
            return true;
        }

        // ASCII and Latin-1 only (#44): no Unicode category data is kept.
        public static bool IsDigit(char c) => c >= '0' && c <= '9';

        public static bool IsAsciiDigit(char c) => c >= '0' && c <= '9';

        public static bool IsAsciiHexDigit(char c) => IsDigit(c) || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

        public static bool IsLetter(char c) =>
            (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= 0xC0 && c <= 0xFF && c != 0xD7 && c != 0xF7);

        public static bool IsAsciiLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

        public static bool IsLetterOrDigit(char c) => IsLetter(c) || IsDigit(c);

        public static bool IsWhiteSpace(char c) => c == ' ' || (c >= '\t' && c <= '\r') || c == 0x85 || c == 0xA0;

        public static bool IsUpper(char c) => (c >= 'A' && c <= 'Z') || (c >= 0xC0 && c <= 0xDE && c != 0xD7);

        public static bool IsLower(char c) => (c >= 'a' && c <= 'z') || (c >= 0xDF && c <= 0xFF && c != 0xF7);

        public static char ToUpperInvariant(char c) =>
            (c >= 'a' && c <= 'z') || (c >= 0xE0 && c <= 0xFE && c != 0xF7) ? (char)(c - 32) : c;

        public static char ToLowerInvariant(char c) =>
            (c >= 'A' && c <= 'Z') || (c >= 0xC0 && c <= 0xDE && c != 0xD7) ? (char)(c + 32) : c;
    }

    public struct Single { }
    public struct Double { }

    public unsafe struct IntPtr : IEquatable<nint>
    {
#pragma warning disable CS0169
        private void* _value;
#pragma warning restore CS0169

        public static nint Zero => 0;

        public bool Equals(nint other) => this == other;

        public override bool Equals(object obj) => obj is nint other && this == other;

        public override int GetHashCode() => (int)this ^ (int)((long)this >> 32);

        public override string ToString() => ((long)this).ToString();
    }

    public unsafe struct UIntPtr : IEquatable<nuint>
    {
#pragma warning disable CS0169
        private void* _value;
#pragma warning restore CS0169

        public static nuint Zero => 0;

        public bool Equals(nuint other) => this == other;

        public override bool Equals(object obj) => obj is nuint other && this == other;

        public override int GetHashCode() => (int)this ^ (int)((ulong)this >> 32);

        public override string ToString() => ((ulong)this).ToString();
    }
}
