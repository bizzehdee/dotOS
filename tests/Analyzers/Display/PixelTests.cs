using System.Runtime.Intrinsics;
using DotOS.DisplaySubsystem;
using DotOS.Gui;
using Xunit;

namespace DotOS.Tests.Analyzers.Display;

/// <summary>The loops that work on four pixels at a time (#100) give the pixels of those that work on one, wherever they begin and however many there are.</summary>
public sealed class PixelTests
{
    private const int Longest = 19;                 // four times four, and what can be left over
    private static readonly uint[] s_alphas = [0, 1, 127, 128, 254, 255];
    private readonly Random _random = new(100);

    // The guest's tests hold the corlib's own type to the same number.
    [Fact]
    public void TheCheckOfTheVectorsHasTheNumberOfDotNet()
    {
        Assert.True(Vector128.IsHardwareAccelerated);
        Assert.Equal(VectorCheck.Expected, VectorCheck.Run());
    }

    [Fact]
    public void ManyPixelsAreLaidOverAsOneIs() => Compare((top, below) => PixelRow.Over(top, below), PixelRow.Over, anyBelow: true);

    [Fact]
    public void ManyPixelsOfAPictureAreBlendedAsOneIs() => Compare((top, below) => PixelBlend.Draw(below, top), (top, below) => PixelBlend.Blend(below, top, top >> 24), anyBelow: false);

    [Fact]
    public void OneColourIsBlendedIntoManyAsIntoOne()
    {
        for (var alpha = 0u; alpha <= 255; alpha++)
        {
            var colour = (alpha << 24) | (uint)_random.Next(1 << 24);
            Compare((_, below) => PixelBlend.Fill(below, colour), (_, below) => PixelBlend.Blend(below, colour, alpha), anyBelow: false, rounds: 1);
        }
    }

    [Theory]
    [InlineData(0xFF)]
    [InlineData(0x80)]
    [InlineData(0)]
    public void ManyPixelsOfALetterAreCoveredAsOneIs(int alpha)
    {
        var colour = ((uint)alpha << 24) | 0x3060C0;
        Compare(
            (top, below) => PixelBlend.Cover(below, Array.ConvertAll(top.ToArray(), each => (byte)(each >> 24)), colour),
            (top, below) => PixelBlend.Blend(below, colour, (((top >> 24) * (uint)alpha) + 127) / 255),
            anyBelow: false);
    }

    private delegate void Row(ReadOnlySpan<uint> top, Span<uint> below);

    private void Compare(Row row, Func<uint, uint, uint> one, bool anyBelow, int rounds = 40)
    {
        for (var round = 0; round < rounds; round++)
        {
            for (var length = 0; length <= Longest; length++)
            {
                for (var start = 0; start < 4; start++)
                {
                    // Now and then all four have the same alpha, which has a way of its own.
                    var same = _random.Next(3) == 0 ? s_alphas[_random.Next(s_alphas.Length)] : 256;
                    var top = Enumerable.Range(0, start + length).Select(_ => Pixel(same)).ToArray();
                    var below = Enumerable.Range(0, start + length + 1).Select(_ => anyBelow ? Pixel(256) : Pixel(0) & 0xFFFFFF).ToArray();
                    var expected = below.Select((each, i) => i < start || i == start + length ? each : one(top[i], each)).ToArray();
                    row(top.AsSpan(start), below.AsSpan(start, length));
                    Assert.Equal(expected, below);
                }
            }
        }
    }

    // Colours that are more than the alpha are among them: an app can say so.
    private uint Pixel(uint alpha) => (alpha < 256 ? alpha : _random.Next(4) == 0 ? s_alphas[_random.Next(s_alphas.Length)] : (uint)_random.Next(256)) << 24 | (uint)_random.Next(1 << 24);
}
