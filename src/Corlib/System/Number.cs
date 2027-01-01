using Internal.Runtime.CompilerHelpers;
using Internal.Runtime.Text;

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

        private static string Floating(ulong bits, in FloatKind kind, string format)
        {
            Span<char> buffer = stackalloc char[FloatFormatting.LongestText];
            return FloatFormatting.TryFormat(bits, kind, format.AsSpan(), buffer, out var written)
                ? new string(buffer.Slice(0, written))
                : FailFast.Because<string>("unsupported number format");
        }

        private static string Signed(long value, int bits, string format)
        {
            Span<char> buffer = stackalloc char[BufferLength];
            if (!NumberFormatting.TryReadFormat(format.AsSpan(), out var kind, out var digits)
                || !NumberFormatting.TryFormatSigned(value, bits, kind, digits, buffer, out var written))
                return FailFast.Because<string>("unsupported number format");
            return new string(buffer.Slice(0, written));
        }

        private static string Unsigned(ulong value, string format)
        {
            Span<char> buffer = stackalloc char[BufferLength];
            if (!NumberFormatting.TryReadFormat(format.AsSpan(), out var kind, out var digits)
                || !NumberFormatting.TryFormat(value, false, kind, digits, buffer, out var written))
                return FailFast.Because<string>("unsupported number format");
            return new string(buffer.Slice(0, written));
        }
    }
}
