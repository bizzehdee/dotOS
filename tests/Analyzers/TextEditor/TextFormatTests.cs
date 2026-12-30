using System.Text;
using DotOS.TextEditor;
using Xunit;

namespace DotOS.Tests.Analyzers.TextEditor;

/// <summary>How the editor (#99) reads and writes a file, against .NET's own UTF-8: what is not changed is written as it was.</summary>
public sealed class TextFormatTests
{
    private static readonly UTF8Encoding s_strict = new(false, throwOnInvalidBytes: true);

    [Theory]
    [InlineData("", false)]
    [InlineData("one\ntwo\n", false)]
    [InlineData("one\r\ntwo", true)]
    [InlineData("one\r\ntwo\n", false)]
    [InlineData("one\rtwo\r\n", true)]
    [InlineData("one\r", false)]
    [InlineData("\uFEFFmarked\r\n", true)]
    [InlineData("é € \U0001F600 \uFFFF \u07FF\u0800\uD7FF\uE000\U00010000\U0010FFFF", false)]
    public void WhatWasReadIsWrittenAsItWas(string text, bool hasReturns)
    {
        var bytes = s_strict.GetBytes(text);
        Assert.True(TextFormat.TryRead(bytes, out var read, out var format));
        Assert.Equal((hasReturns, text.StartsWith('\uFEFF')), (format.HasReturns, format.HasMark));
        Assert.Equal((hasReturns ? text.Replace("\r\n", "\n") : text).TrimStart('\uFEFF'), read);
        Assert.Equal(bytes, format.Write(read));
        Assert.Equal(s_strict.GetBytes((format.HasMark ? "\uFEFF" : "") + "a" + (hasReturns ? "\r\n" : "\n") + "b"), format.Write("a\nb"));
    }

    /// <summary>Every one of two bytes, and three and four around each limit, is taken when .NET takes it and refused otherwise.</summary>
    [Fact]
    public void WhatIsNotUtf8IsRefused()
    {
        byte[] edges = [0x00, 0x41, 0x7F, 0x80, 0x8F, 0x90, 0x9F, 0xA0, 0xBF, 0xC0, 0xC2, 0xDF, 0xE0, 0xE1, 0xED, 0xEE, 0xEF, 0xF0, 0xF1, 0xF4, 0xF5, 0xFF];
        var two = from a in Enumerable.Range(0, 256) from b in Enumerable.Range(0, 256) select new[] { (byte)a, (byte)b };
        var three = from a in edges from b in edges from c in edges select new[] { a, b, c };
        var four = from a in edges from b in edges from c in edges from d in edges select new[] { a, b, c, d };
        var taken = 0;
        foreach (var bytes in two.Concat(three).Concat(four))
        {
            string? expected = null;
            try
            {
                expected = s_strict.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
            }

            var isText = TextFormat.TryRead(bytes, out var text, out var format);
            Assert.Equal(expected != null, isText);
            if (!isText)
                continue;
            taken++;
            Assert.Equal(expected!.Replace(format.HasReturns ? "\r\n" : "\0\0\0\0\0", "\n"), text);
            Assert.Equal(bytes, format.Write(text));
        }

        Assert.True(taken > 10_000);
    }

    [Fact]
    public void HalfOfAPairIsWrittenAsUnknown() => Assert.Equal("a\uFFFDb\uFFFD"u8.ToArray(), TextFormat.Usual.Write("a\uD83Db\uDE00"));
}
