using System.Globalization;
using System.Numerics;
using Internal.Runtime.Text;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>How the corlib writes and reads <c>float</c> and <c>double</c> (#121), against what the real BCL gives.</summary>
public sealed class FloatTextTests
{
    private static readonly string[] s_formats =
    [
        "", "R", "r", "G", "g", "G0", "G1", "G2", "G5", "g7", "G9", "G15", "G16", "G17", "G20", "G40", "F", "f0", "F0", "F1", "F2", "F3", "F6", "F15", "F20", "F99",
        "E", "e", "E0", "E1", "e2", "E5", "E9", "E15", "E16", "E17", "E30", "E99",
    ];

    private static readonly double[] s_special =
    [
        0, -0.0, 1, -1, double.NaN, double.PositiveInfinity, double.NegativeInfinity, double.MaxValue, double.MinValue, double.Epsilon, -double.Epsilon,
        2.2250738585072014E-308, 2.225073858507201E-308, 0.5, 1.5, 2.5, 3.5, 0.125, 0.375, 0.25, 0.75, 0.05, 0.005, 0.15, 1.005, 9.5, 99.5, 999.5, 0.95, 0.995, 9.995, 0.1, 0.2, 0.3,
        0.0001, 0.00001, 0.00012345, 0.000099995, 123456789012345, 1234567890123456, 12345678901234567, 999999999999999, 9999999999999999, 1e14, 1e15, 1e16, 1e17, 1e21, 1e22, 1e23,
        9007199254740991, 9007199254740992, 9007199254740993, 4503599627370496.5, 4503599627370497.5, 5e-324, 1e-323, 1.7976931348623157e308, -123.456, 1e100, 1e-100, 1e-5, 1e-4,
    ];

    [Fact]
    public void WritesSpecialNumbersAsTheBclDoesInEveryFormat()
    {
        foreach (var value in s_special)
        {
            foreach (var format in s_formats)
                Same(value, format);
        }
    }

    [Fact]
    public void WritesEveryPowerOfTwoAndOfTenAndTheirNeighbours()
    {
        for (var exponent = -1074; exponent < 1024; exponent++)
            AroundIt(Math.ScaleB(1, exponent));
        for (var exponent = -323; exponent <= 308; exponent++)
            AroundIt(double.Parse($"1e{exponent}", CultureInfo.InvariantCulture));

        static void AroundIt(double value)
        {
            foreach (var near in new[] { value, Math.BitDecrement(value), Math.BitIncrement(value) })
            {
                foreach (var format in new[] { "", "G17", "G3", "E2", "F2" })
                    Same(near, format);
                Same((float)near, "");
                SameRead(near.ToString(CultureInfo.InvariantCulture));
            }
        }
    }

    [Fact]
    public void WritesAndReadsRandomNumbersOfEverySize()
    {
        var random = new Random(121);
        for (var i = 0; i < 1_000_000; i++)
        {
            var bits = (ulong)random.NextInt64(long.MinValue, long.MaxValue);
            // Every other one has few bits, as most numbers in programs do.
            if (i % 2 == 0)
                bits &= ~0UL << random.Next(64);
            var value = BitConverter.UInt64BitsToDouble(bits);
            var narrow = BitConverter.UInt32BitsToSingle((uint)(bits >> 32));
            var text = Same(value, "");
            var narrowText = Same(narrow, "");
            if (!double.IsNaN(value))
                Assert.Equal(BitConverter.DoubleToUInt64Bits(value), Read(text, FloatKind.Double));
            if (!float.IsNaN(narrow))
                Assert.Equal(BitConverter.SingleToUInt32Bits(narrow), (uint)Read(narrowText, FloatKind.Single));
            if (i % 10 == 0)
            {
                Same(value, s_formats[i / 10 % s_formats.Length]);
                Same(narrow, s_formats[i / 10 % s_formats.Length]);
            }
        }
    }

    [Fact]
    public void WritesDecimalFractionsAsTheBclDoesInEveryFormat()
    {
        var random = new Random(1210);
        for (var i = 0; i < 40_000; i++)
        {
            var value = random.Next(-1_000_000, 1_000_000) / Math.Pow(10, random.Next(9)) + (i % 3 == 0 ? random.Next(64) / 64.0 : 0);
            Same(value, s_formats[i % s_formats.Length]);
            Same((float)value, s_formats[i % s_formats.Length]);
        }
    }

    [Fact]
    public void ReadsRandomDigitsAsTheBclDoes()
    {
        var random = new Random(1211);
        for (var i = 0; i < 300_000; i++)
        {
            var digits = string.Concat(Enumerable.Range(0, random.Next(1, i % 100 == 0 ? 900 : 25)).Select(_ => (char)('0' + random.Next(10))));
            var point = random.Next(-1, digits.Length + 1);
            if (point >= 0)
                digits = digits.Insert(point, ".");
            if (i % 2 == 0)
                digits += $"e{random.Next(i % 4 == 0 ? -340 : -30, i % 4 == 0 ? 320 : 30)}";
            SameRead(digits);
        }
    }

    /// <summary>Exactly in the middle the even one is right; a 1 hundreds of digits later, and it is the other.</summary>
    [Fact]
    public void ReadsTheMiddleBetweenTwoNumbers()
    {
        var random = new Random(1212);
        for (var i = 0; i < 3_000; i++)
        {
            var bits = i < 10 ? (ulong)i : i < 20 ? 0x7FEF_FFFF_FFFF_FFFFUL - (ulong)(i - 10) : (ulong)random.NextInt64(0, 0x7FEF_FFFF_FFFF_FFFF);
            FloatKind.Double.Split(bits, out var mantissa, out var exponent);
            var middle = Exactly(2 * new BigInteger(mantissa) + 1, exponent - 1);
            var even = bits + (bits & 1);
            Assert.Equal(even, SameRead(middle));
            Assert.Equal(even, SameRead(middle + new string('0', 1000)));
            Assert.Equal(bits + 1, SameRead(middle + new string('0', 1000) + "1"));
            Assert.Equal(bits, SameRead(Exactly((2 * new BigInteger(mantissa) + 1) * BigInteger.Pow(2, 60) - 1, exponent - 61)));
        }

        // mantissa * 2^exponent with all its digits, and a point.
        static string Exactly(BigInteger mantissa, int exponent)
        {
            if (exponent >= 0)
                return (mantissa * BigInteger.Pow(2, exponent)).ToString(CultureInfo.InvariantCulture) + ".";
            var digits = (mantissa * BigInteger.Pow(5, -exponent)).ToString(CultureInfo.InvariantCulture).PadLeft(-exponent + 1, '0');
            return digits.Insert(digits.Length + exponent, ".");
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("-")]
    [InlineData("+.")]
    [InlineData("e5")]
    [InlineData(".e5")]
    [InlineData("1e")]
    [InlineData("1e+")]
    [InlineData("1e5.5")]
    [InlineData("1e5 5")]
    [InlineData("1..2")]
    [InlineData("1.2.3")]
    [InlineData("--1")]
    [InlineData("+-1")]
    [InlineData("- 1")]
    [InlineData("1-")]
    [InlineData("0x10")]
    [InlineData("1 2")]
    [InlineData("12a")]
    [InlineData("1f")]
    [InlineData("Infinit")]
    [InlineData("Inf")]
    [InlineData("NaNs")]
    [InlineData(",1")]
    [InlineData("1.,2")]
    [InlineData("1.2,3")]
    [InlineData("1")]
    [InlineData("  \t-1.50  \r\n")]
    [InlineData("+1")]
    [InlineData("5.")]
    [InlineData(".5")]
    [InlineData("-.5")]
    [InlineData("00000.000001")]
    [InlineData("0000100000")]
    [InlineData("1,234,567.5")]
    [InlineData("1,2,,3")]
    [InlineData("12,")]
    [InlineData("12,.5")]
    [InlineData("0")]
    [InlineData("-0")]
    [InlineData("-0.000e99")]
    [InlineData("0e999999999999")]
    [InlineData("1e999999999999")]
    [InlineData("-1E400")]
    [InlineData("1e-999999999999")]
    [InlineData("1e-400")]
    [InlineData("1E+05")]
    [InlineData("1e0000000000000000000000000000005")]
    [InlineData("NaN")]
    [InlineData("nan")]
    [InlineData("-NaN")]
    [InlineData("+NaN")]
    [InlineData("Infinity")]
    [InlineData("-infinity")]
    [InlineData("+INFINITY")]
    [InlineData("1.7976931348623158e308")]
    [InlineData("1.7976931348623159e308")]
    [InlineData("3.4028235677973366e38")]
    [InlineData("3.4028235677973365e38")]
    [InlineData("2.4703282292062327e-324")]
    [InlineData("2.4703282292062328e-324")]
    [InlineData("7.006492321624085e-46")]
    [InlineData("7.006492321624086e-46")]
    public void ReadsOrRefusesWhatTheBclDoes(string text) => SameRead(text);

    /// <summary>What the kernel tests compare the corlib with on each architecture.</summary>
    [Fact]
    public void TheCheckForTheGuestHasTheBclsResult()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Assert.Equal(FloatCheck.Expected, FloatCheck.Run());
    }

    [Theory]
    [InlineData("N2")]
    [InlineData("C")]
    [InlineData("P")]
    [InlineData("X")]
    [InlineData("D3")]
    [InlineData("0.00")]
    [InlineData("F2x")]
    [InlineData("F100")]
    [InlineData("F99999999999999")]
    public void RefusesFormatsItDoesNotKnow(string format)
    {
        Span<char> buffer = stackalloc char[FloatFormatting.LongestText];
        Assert.False(FloatFormatting.TryFormat(0x3FF0_0000_0000_0000, FloatKind.Double, format, buffer, out var written));
        Assert.Equal(0, written);
    }

    [Fact]
    public void WritesOnlyWhatFitsWhole()
    {
        Span<char> buffer = stackalloc char[FloatFormatting.LongestText];
        foreach (var format in s_formats)
        {
            var bits = BitConverter.DoubleToUInt64Bits(double.MinValue);
            Assert.True(FloatFormatting.TryFormat(bits, FloatKind.Double, format, buffer, out var length));
            Assert.True(FloatFormatting.TryFormat(bits, FloatKind.Double, format, buffer[..length], out _));
            Assert.False(FloatFormatting.TryFormat(bits, FloatKind.Double, format, buffer[..(length - 1)], out var written));
            Assert.Equal(0, written);
        }
    }

    private static string Same(double value, string format)
    {
        var text = Write(BitConverter.DoubleToUInt64Bits(value), FloatKind.Double, format);
        var expected = value.ToString(format, CultureInfo.InvariantCulture);
        Assert.True(expected == text, $"double {BitConverter.DoubleToUInt64Bits(value):X16} as '{format}': '{text}', and not '{expected}'");
        return text;
    }

    private static string Same(float value, string format)
    {
        var text = Write(BitConverter.SingleToUInt32Bits(value), FloatKind.Single, format);
        var expected = value.ToString(format, CultureInfo.InvariantCulture);
        Assert.True(expected == text, $"float {BitConverter.SingleToUInt32Bits(value):X8} as '{format}': '{text}', and not '{expected}'");
        return text;
    }

    private static string Write(ulong bits, FloatKind kind, string format)
    {
        Span<char> buffer = stackalloc char[FloatFormatting.LongestText];
        Assert.True(FloatFormatting.TryFormat(bits, kind, format, buffer, out var written), format);
        return new string(buffer[..written]);
    }

    private static ulong SameRead(string text)
    {
        var isNumber = double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var expected);
        Assert.True(isNumber == FloatParsing.TryParse(text, FloatKind.Double, out var bits), $"'{text}' is {(isNumber ? "a" : "no")} number");
        Assert.True(BitConverter.DoubleToUInt64Bits(expected) == bits, $"double '{text}' is {bits:X16}, and not {BitConverter.DoubleToUInt64Bits(expected):X16}");
        float.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var narrow);
        Assert.Equal(isNumber, FloatParsing.TryParse(text, FloatKind.Single, out var narrowBits));
        Assert.True(BitConverter.SingleToUInt32Bits(narrow) == narrowBits, $"float '{text}' is {narrowBits:X8}, and not {BitConverter.SingleToUInt32Bits(narrow):X8}");
        return bits;
    }

    private static ulong Read(string text, FloatKind kind)
    {
        Assert.True(FloatParsing.TryParse(text, kind, out var bits), text);
        return bits;
    }
}
