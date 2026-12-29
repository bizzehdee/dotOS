using DotKernel.ConsoleSubsystem;
using DotKernel.DisplaySubsystem;
using Xunit;

namespace DotKernel.Tests.Analyzers.Display;

/// <summary>The console's text on the screen (#94), the formats of framebuffers, and the text kept for a screen that comes later.</summary>
public sealed class TextScreenTests
{
    private const int Columns = 10;
    private const int Rows = 4;

    [Fact]
    public void TextRunsOnScrollsAndGoesBack()
    {
        var screen = New();
        screen.Write("one\ntwo\tx\n0123456789");
        Assert.Equal(["one", "two     x", "0123456789", ""], Lines(screen));

        // A full row is only left for the next character, and going back finds the row that went on.
        screen.Write("A\b \b\b \b");
        Assert.Equal(["one", "two     x", "012345678", ""], Lines(screen));
        screen.Write("9AB\nlast\nnew");
        Assert.Equal(["0123456789", "AB", "last", "new"], Lines(screen));

        // Not from the start of a line that a newline began.
        screen.Write("\nz\b\b\by");
        Assert.Equal(["AB", "last", "new", "y"], Lines(screen));
    }

    [Fact]
    public void OnlyTheTwoSequencesOfThePromptChangeAnything()
    {
        var screen = New();
        screen.Write("a\u001b[7mb\u001b[0mc");
        Assert.Equal("abc", Lines(screen)[0]);
        Assert.Equal([false, true, false], Enumerable.Range(0, 3).Select(i => screen.IsInverse(i, 0)));

        // Another does nothing, and what is not ASCII is a question mark.
        screen.Write("\u001b[2J\u001b[Hd\u00e9\r\u0007");
        Assert.Equal("abcd?", Lines(screen)[0]);
    }

    [Fact]
    public void WhatChangedCoversEveryPixelThatDid()
    {
        var random = new Random(94);
        const string Letters = "ab \n\t\b\u001b[7m0XYZ~";
        for (var run = 0; run < 200; run++)
        {
            var screen = New(5, 7);
            var before = Pixels(screen);
            screen.TakeChanged();
            for (var step = 0; step < 40; step++)
            {
                screen.Write(string.Concat(Enumerable.Range(0, random.Next(1, 12)).Select(_ => Letters[random.Next(Letters.Length)])));
                var changed = screen.TakeChanged();
                var after = Pixels(screen);
                for (var i = 0; i < after.Length; i++)
                    Assert.True(after[i] == before[i] || changed.Contains(i % screen.Width, i / screen.Width), $"run {run}, step {step}: pixel {i % screen.Width}, {i / screen.Width}");
                before = after;
            }
        }
    }

    [Fact]
    public void EveryPartOfARowIsWhatTheWholeRowHas()
    {
        var screen = New(5, 7);
        screen.Write("\u001b[7mAg\u001b[0m#\nW");
        var whole = Pixels(screen);
        for (var y = 0; y < screen.Height; y++)
        {
            for (var x = 0; x < screen.Width; x++)
            {
                var part = new uint[Math.Min(13, screen.Width - x)];
                screen.CopyRow(x, y, part);
                Assert.Equal(whole.AsSpan(y * screen.Width + x, part.Length).ToArray(), part);
            }
        }

        // The top bar of the W's neighbour above, which is empty, and a letter's ink.
        Assert.Contains(whole, pixel => pixel != whole[^1]);
    }

    [Fact]
    public void AScreenSmallerThanALetterIsNoTrouble()
    {
        var screen = new TextScreen(3, 5);
        screen.Write("abc\n\b\t");
        screen.CopyRow(0, 4, new uint[3]);
        Assert.Equal((1, 1), (screen.Columns, screen.Rows));
    }

    [Theory]
    [InlineData(32, 8, 16, 8, 8, 8, 0, "56341200")]
    [InlineData(32, 8, 0, 8, 8, 8, 16, "12345600")]
    [InlineData(24, 8, 16, 8, 8, 8, 0, "563412")]
    [InlineData(16, 5, 11, 6, 5, 5, 0, "AA11")]        // 00010 001101 01010
    [InlineData(16, 5, 10, 5, 5, 5, 0, "CA08")]        // 0 00010 00110 01010
    public void PixelsAreConverted(uint bits, byte redSize, byte redShift, byte greenSize, byte greenShift, byte blueSize, byte blueShift, string expected)
    {
        var format = PixelFormat.Create(bits, redSize, redShift, greenSize, greenShift, blueSize, blueShift);
        Assert.NotNull(format);
        var bytes = new byte[2 * format.BytesPerPixel];
        format.Convert([0xFF123456, 0x00123456], bytes);
        Assert.Equal(expected + expected, Convert.ToHexString(bytes));
        Assert.Equal(expected == "56341200", format.IsOurs);
    }

    [Fact]
    public void AFormatThatDoesNotFitAPixelIsRefused()
    {
        Assert.Null(PixelFormat.Create(8, 3, 5, 3, 2, 2, 0));
        Assert.Null(PixelFormat.Create(16, 8, 9, 6, 5, 5, 0));
        Assert.Null(PixelFormat.Create(32, 10, 20, 8, 8, 8, 0));
        Assert.Null(PixelFormat.Create(32, 8, 255, 8, 8, 8, 0));
    }

    [Fact]
    public void ThePointersTipIsItsCorner()
    {
        var picture = new PointerPicture();
        var row = new uint[PointerPicture.Width];
        for (var y = 0; y < PointerPicture.Height; y++)
        {
            picture.CopyRow(0, y, row);
            if (y == 0)
                Assert.Equal((0xFF000000u, 0u), (row[0], row[1]));
        }
    }

    [Fact]
    public void TheLastTextIsKeptFromAWholeLineOn()
    {
        var recent = new RecentText();
        Assert.Equal("", recent.Read());
        recent.Add("a\n");
        recent.Add("b");
        Assert.Equal("a\nb", recent.Read());

        var all = "a\nb";
        for (var i = 0; i < 5000; i++)
        {
            recent.Add("line " + i + "\n");
            all += "line " + i + "\n";
        }

        var kept = recent.Read();
        Assert.EndsWith(kept, all);
        Assert.StartsWith("line ", kept);
        Assert.InRange(kept.Length, RecentText.Capacity - 20, RecentText.Capacity);
    }

    private static TextScreen New(int extraWidth = 0, int extraHeight = 0) => new(Columns * Font.Width + extraWidth, Rows * Font.Height + extraHeight);

    private static string[] Lines(TextScreen screen) => [.. Enumerable.Range(0, screen.Rows).Select(row => screen.Line(row).TrimEnd())];

    private static uint[] Pixels(TextScreen screen)
    {
        var pixels = new uint[screen.Width * screen.Height];
        for (var y = 0; y < screen.Height; y++)
            screen.CopyRow(0, y, pixels.AsSpan(y * screen.Width, screen.Width));
        return pixels;
    }
}
