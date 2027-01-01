using Internal.Runtime.CompilerHelpers;
using Internal.Runtime.Text;
using System.Globalization;

namespace System
{
    /// <summary>The primitives' <c>ToString</c> (#44): a stack buffer through <see cref="NumberFormatting"/>, then one string.</summary>
    internal static class Number
    {
        // The longest result: 20 digits and a sign, or a requested width of up to 99 digits.
        private const int BufferLength = 128;

        public static string Format(sbyte value, string format) => Signed(value, 8, format);

        public static string Format(short value, string format) => Signed(value, 16, format);

        public static string Format(int value, string format) => Signed(value, 32, format);

        public static string Format(long value, string format) => Signed(value, 64, format);

        public static string Format(byte value, string format) => Unsigned(value, format);

        public static string Format(ushort value, string format) => Unsigned(value, format);

        public static string Format(uint value, string format) => Unsigned(value, format);

        public static string Format(ulong value, string format) => Unsigned(value, format);

        public static string Format(double value, string format) => Floating(double.Bits(value), FloatKind.Double, format);

        public static string Format(float value, string format) => Floating(float.Bits(value), FloatKind.Single, format);

        /// <summary>The text that <c>Parse</c> is to read, which throws for null, unlike <c>TryParse</c>.</summary>
        public static ReadOnlySpan<char> TextOf(string text)
        {
            if (text == null)
                FailFast.Because(ExceptionKind.ArgumentNull, "Parse: null text");
            return text.AsSpan();
        }

        /// <summary>Throws what <c>Parse</c> throws for a text that it could not take: an overflow when it is a number all the same.</summary>
        public static void FailToParse(ReadOnlySpan<char> text, NumberStyles style)
        {
            if (NumberFormatting.IsNumber(text, (style & NumberStyles.AllowHexSpecifier) != 0))
                FailFast.Because(ExceptionKind.Overflow, "the number is out of the range of its type");
            FailFast.Because(ExceptionKind.Format, "the text is not a number");
        }

        private static string Floating(ulong bits, in FloatKind kind, string format)
        {
            Span<char> buffer = stackalloc char[FloatFormatting.LongestText];
            return FloatFormatting.TryFormat(bits, kind, format.AsSpan(), buffer, out var written)
                ? new string(buffer.Slice(0, written))
                : FailFast.Because<string>(ExceptionKind.Format, "unsupported number format");
        }

        private static string Signed(long value, int bits, string format)
        {
            Span<char> buffer = stackalloc char[BufferLength];
            if (!NumberFormatting.TryReadFormat(format.AsSpan(), out var kind, out var digits)
                || !NumberFormatting.TryFormatSigned(value, bits, kind, digits, buffer, out var written))
                return FailFast.Because<string>(ExceptionKind.Format, "unsupported number format");
            return new string(buffer.Slice(0, written));
        }

        private static string Unsigned(ulong value, string format)
        {
            Span<char> buffer = stackalloc char[BufferLength];
            if (!NumberFormatting.TryReadFormat(format.AsSpan(), out var kind, out var digits)
                || !NumberFormatting.TryFormat(value, false, kind, digits, buffer, out var written))
                return FailFast.Because<string>(ExceptionKind.Format, "unsupported number format");
            return new string(buffer.Slice(0, written));
        }
    }
}
