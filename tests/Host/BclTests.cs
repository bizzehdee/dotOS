using DotKernel.User.Runtime;
using Internal.Runtime.Text;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>
/// The corlib's pure number formatting and parsing (#44), against what the real BCL gives, and the per-process string-hash
/// key derivation.
/// </summary>
public sealed class BclTests
{
    [Theory]
    [InlineData(0L, "", "0")]
    [InlineData(-1L, "", "-1")]
    [InlineData(long.MinValue, "", "-9223372036854775808")]
    [InlineData(long.MaxValue, "D", "9223372036854775807")]
    [InlineData(42L, "D5", "00042")]
    [InlineData(-42L, "D5", "-00042")]
    [InlineData(255L, "X", "FF")]
    [InlineData(255L, "x4", "00ff")]
    [InlineData(-1L, "X", "FFFFFFFFFFFFFFFF")]
    public void FormatsLongsAsTheBclDoes(long value, string format, string expected)
    {
        Assert.Equal(expected, Format(value, 64, format));
        Assert.Equal(value.ToString(format, System.Globalization.CultureInfo.InvariantCulture), Format(value, 64, format));
    }

    [Fact]
    public void FormatsEveryWidthLikeTheBclOverRandomValues()
    {
        var random = new Random(44);
        string[] formats = ["", "D", "D12", "X", "x8"];
        Span<char> buffer = stackalloc char[128];
        for (var i = 0; i < 20_000; i++)
        {
            var raw = random.NextInt64(long.MinValue, long.MaxValue);
            var format = formats[i % formats.Length];
            Assert.Equal(((int)raw).ToString(format), Format((int)raw, 32, format));
            Assert.Equal(((short)raw).ToString(format), Format((short)raw, 16, format));
            Assert.Equal(((sbyte)raw).ToString(format), Format((sbyte)raw, 8, format));
            Assert.Equal(raw.ToString(format), Format(raw, 64, format));
            var unsigned = (ulong)raw;
            Assert.True(NumberFormatting.TryReadFormat(format, out var kind, out var digits));
            Assert.True(NumberFormatting.TryFormat(unsigned, false, kind, digits, buffer, out var written));
            Assert.Equal(unsigned.ToString(format), new string(buffer[..written]));
        }
    }

    [Fact]
    public void RefusesFormatsItDoesNotKnowAndBuffersTooSmall()
    {
        Assert.False(NumberFormatting.TryReadFormat("N2", out _, out _));
        Assert.False(NumberFormatting.TryReadFormat("Dx", out _, out _));
        Span<char> small = stackalloc char[3];
        Assert.False(NumberFormatting.TryFormat(1234, false, 'D', 0, small, out var written));
        Assert.Equal(0, written);
        Assert.False(NumberFormatting.TryFormat(12, true, 'D', 0, small[..2], out _));
    }

    [Theory]
    [InlineData("0", 32, 0L)]
    [InlineData("  -2147483648 ", 32, -2147483648L)]
    [InlineData("+2147483647", 32, 2147483647L)]
    [InlineData("-128", 8, -128L)]
    [InlineData("9223372036854775807", 64, long.MaxValue)]
    [InlineData("-9223372036854775808", 64, long.MinValue)]
    public void ParsesSignedNumbersAtTheirLimits(string text, int bits, long expected)
    {
        var (min, max) = Range(bits);
        Assert.True(NumberFormatting.TryParseSigned(text, false, bits, min, max, out var value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("2147483648", 32)]
    [InlineData("-2147483649", 32)]
    [InlineData("128", 8)]
    [InlineData("9223372036854775808", 64)]
    [InlineData("", 32)]
    [InlineData("-", 32)]
    [InlineData("12a", 32)]
    [InlineData("1 2", 32)]
    [InlineData("0x10", 32)]
    public void RefusesSignedNumbersOutOfRangeOrMalformed(string text, int bits)
    {
        var (min, max) = Range(bits);
        Assert.False(NumberFormatting.TryParseSigned(text, false, bits, min, max, out _));
    }

    [Fact]
    public void ParsesHexAsTwosComplementAndUnsignedToItsMaximum()
    {
        Assert.True(NumberFormatting.TryParseSigned("FFFFFFFF", true, 32, int.MinValue, int.MaxValue, out var minusOne));
        Assert.Equal(-1L, minusOne);
        Assert.True(NumberFormatting.TryParseSigned("80", true, 8, sbyte.MinValue, sbyte.MaxValue, out var smallest));
        Assert.Equal(-128L, smallest);
        Assert.False(NumberFormatting.TryParseSigned("100000000", true, 32, int.MinValue, int.MaxValue, out _));
        Assert.True(NumberFormatting.TryParseUnsigned("18446744073709551615", false, ulong.MaxValue, out var biggest));
        Assert.Equal(ulong.MaxValue, biggest);
        Assert.False(NumberFormatting.TryParseUnsigned("18446744073709551616", false, ulong.MaxValue, out _));
        Assert.False(NumberFormatting.TryParseUnsigned("-1", false, ulong.MaxValue, out _));
        Assert.True(NumberFormatting.TryParseUnsigned("ff", true, byte.MaxValue, out var ff));
        Assert.Equal(255UL, ff);
        Assert.False(NumberFormatting.TryParseUnsigned("100", true, byte.MaxValue, out _));
    }

    [Fact]
    public void ParsesWhatItFormatsOverRandomValues()
    {
        var random = new Random(4444);
        Span<char> buffer = stackalloc char[64];
        for (var i = 0; i < 20_000; i++)
        {
            var value = random.NextInt64(long.MinValue, long.MaxValue);
            Assert.True(NumberFormatting.TryFormatSigned(value, 64, 'D', 0, buffer, out var written));
            Assert.True(NumberFormatting.TryParseSigned(buffer[..written], false, 64, long.MinValue, long.MaxValue, out var back));
            Assert.Equal(value, back);
            Assert.True(NumberFormatting.TryFormatSigned(value, 64, 'X', 0, buffer, out written));
            Assert.True(NumberFormatting.TryParseSigned(buffer[..written], true, 64, long.MinValue, long.MaxValue, out back));
            Assert.Equal(value, back);
        }
    }

    [Fact]
    public void DerivesAStringHashKeyThatDependsOnEveryRandomBitAndHidesThem()
    {
        HashKeys.Derive(1, 2, out var a0, out var a1);
        HashKeys.Derive(1, 2, out var b0, out var b1);
        Assert.Equal((a0, a1), (b0, b1));
        Assert.NotEqual(a0, a1);
        Assert.NotEqual(1UL, a0);
        Assert.NotEqual(2UL, a1);
        var seen = new HashSet<ulong> { a0 };
        for (var bit = 0; bit < 64; bit++)
        {
            HashKeys.Derive(1UL ^ (1UL << bit), 2, out var c0, out _);
            HashKeys.Derive(1, 2UL ^ (1UL << bit), out var d0, out _);
            Assert.True(seen.Add(c0));
            Assert.True(seen.Add(d0));
        }
    }

    private static string Format(long value, int bits, string format)
    {
        Span<char> buffer = stackalloc char[128];
        Assert.True(NumberFormatting.TryReadFormat(format, out var kind, out var digits));
        Assert.True(NumberFormatting.TryFormatSigned(value, bits, kind, digits, buffer, out var written));
        return new string(buffer[..written]);
    }

    private static (long Min, long Max) Range(int bits) => bits == 64 ? (long.MinValue, long.MaxValue) : (-(1L << (bits - 1)), (1L << (bits - 1)) - 1);
}
