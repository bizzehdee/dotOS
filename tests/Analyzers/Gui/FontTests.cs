using DotKernel.Abi;
using DotKernel.Gui;
using Xunit;

namespace DotKernel.Tests.Analyzers.Gui;

/// <summary>Fonts (#96): outlines whose area is known, the fonts that the system has, and files that are damaged.</summary>
public sealed class FontTests
{
    // At 16 pixels, 64 units are one.
    private const int Pixels = 16;
    private const int Unit = FontBuilder.UnitsPerEm / Pixels;
    private const int Offsets = 2;

    private static readonly byte[] s_square = FontBuilder.Simple([(0, 0, true), (0, 256, true), (256, 256, true), (256, 0, true)]);

    public static TheoryData<string> SystemFonts => ["sans.ttf", "mono.ttf"];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOutlineCoversWhatLiesInIt(bool isLongMap)
    {
        var builder = new FontBuilder { IsLongMap = isLongMap };
        builder.Add(0, 640, []);
        // Three quarters of a pixel right and a half up: 2 by 1.5 pixels.
        builder.Add('a', 512, FontBuilder.Simple([(48, 32, true), (48, 128, true), (176, 128, true), (176, 32, true)]));
        // A triangle, the other way round.
        builder.Add('b', 512, FontBuilder.Simple([(0, 0, true), (256, 0, true), (0, 256, true)]));
        // With a hole.
        builder.Add('c', 512, FontBuilder.Simple([(0, 0, true), (0, 256, true), (256, 256, true), (256, 0, true)], [(64, 64, true), (192, 64, true), (192, 192, true), (64, 192, true)]));
        var font = Read(builder.Build()).At(Pixels);

        var glyph = font.Find('a');
        Assert.Equal((0, 2, 3, 2, 8), (glyph.Left, glyph.Top, glyph.Width, glyph.Height, glyph.Advance));
        Assert.Equal([64, 255, 191, 32, 128, 96], glyph.Coverage);

        glyph = font.Find('b');
        Assert.Equal((4, 4), (glyph.Width, glyph.Height));
        Assert.Equal([128, 0, 0, 0, 255, 128, 0, 0, 255, 255, 128, 0, 255, 255, 255, 128], glyph.Coverage);

        glyph = font.Find('c');
        Assert.Equal([255, 255, 255, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255, 255, 255, 255], glyph.Coverage);
        Assert.Equal((12, 16), (font.Ascent, font.LineHeight));
        // What it does not have, also beyond the first 65,536.
        Assert.Equal((0, 10), (font.Find('z').Width, font.Find(0x1F600).Advance));
    }

    [Fact]
    public void ACurveIsRound()
    {
        // A circle from four points on it is not one exactly with such curves; the area under each is known: a quarter has r*r*5/6.
        const int radius = 512;
        var on = FontBuilder.Simple([(radius, 0, true), (0, 0, false), (0, radius, true), (0, 2 * radius, false), (radius, 2 * radius, true), (2 * radius, 2 * radius, false), (2 * radius, radius, true), (2 * radius, 0, false)]);
        // The same with none of the points between, and beginning elsewhere.
        var off = FontBuilder.Simple([(0, 0, false), (0, 2 * radius, false), (2 * radius, 2 * radius, false), (2 * radius, 0, false)]);
        var builder = new FontBuilder();
        builder.Add('a', 512, on);
        builder.Add('b', 512, off);
        var font = Read(builder.Build()).At(128);
        var area = font.Find('a').Coverage.Sum(part => part / 255.0);
        // The lines that a curve is drawn with miss it by a sixteenth of a pixel at most, and it is about 400 long.
        Assert.Equal(4 * 64 * 64 * 5 / 6.0, area, tolerance: 25);
        Assert.Equal(font.Find('a').Coverage, font.Find('b').Coverage);
    }

    [Fact]
    public void ACharacterCanBeMadeOfOthers()
    {
        var builder = new FontBuilder();
        var square = builder.Add('s', 512, s_square);
        builder.Add('a', 700, FontBuilder.Composite((Offsets, square, [0, 0]), (Offsets | 0x200, square, [512, 128])));
        // Half as large, then moved by what it says, and by half of that.
        builder.Add('b', 700, FontBuilder.Composite((Offsets | 8, square, [256, 0, 0x2000])));
        builder.Add('c', 700, FontBuilder.Composite((Offsets | 8 | 0x800, square, [256, 0, 0x2000])));
        // The second one's point 0 on the first one's point 2.
        builder.Add('d', 700, FontBuilder.Composite((Offsets, square, [0, 0]), (0, square, [2, 0])));
        // Turned by a quarter to the left.
        builder.Add('e', 700, FontBuilder.Composite((Offsets | 0x80, square, [0, 0, 0, 0x4000, -0x4000, 0])));
        var itself = builder.Add('f', 700, []);
        var font = Read(builder.Build()).At(Pixels);

        Assert.Equal((0, 6, 12, 6, 8), Shape(font.Find('a')));
        Assert.Equal(2 * 16 * 255, font.Find('a').Coverage.Sum(part => part));
        Assert.Equal((4, 2, 2, 2, 11), Shape(font.Find('b')));
        Assert.Equal((2, 2, 2, 2, 11), Shape(font.Find('c')));
        Assert.Equal((0, 8, 8, 8, 11), Shape(font.Find('d')));
        Assert.Equal((-4, 4, 4, 4, 11), Shape(font.Find('e')));
        Assert.Equal((0, 0, 0, 0, 11), Shape(font.Find('f')));

        // One that is a part of itself is empty.
        var circle = new FontBuilder();
        circle.Add('a', 640, FontBuilder.Composite((Offsets, 0, [0, 0]), (Offsets, 0, [0, 0])));
        Assert.Equal((0, 0, 0, 0, 10), Shape(Read(circle.Build()).At(Pixels).Find('a')));
        Assert.Equal(6, itself);

        static (int, int, int, int, int) Shape(Glyph glyph) => (glyph.Left, glyph.Top, glyph.Width, glyph.Height, glyph.Advance);
    }

    [Fact]
    public void TextIsAsWideAsItsCharactersAndPairs()
    {
        var builder = new FontBuilder();
        var a = builder.Add('a', 8 * Unit, s_square);
        var b = builder.Add('b', 6 * Unit, s_square);
        builder.Pair(a, b, -2 * Unit);
        builder.Pair(b, b, Unit);
        var font = Read(builder.Build()).At(Pixels);
        Assert.Equal((8, 12, 14, 13), (font.Measure("a"), font.Measure("ab"), font.Measure("ba"), font.Measure("bb")));
        Assert.Equal([0, 0, 1, 1, 2, 2], new[] { -5, 3, 4, 8, 10, 100 }.Select(x => font.IndexAt("ab", x)));
        // Two chars that are one character are never taken apart.
        Assert.Equal(3, font.IndexAt("a\U0001F600", 13));
    }

    [Theory]
    [MemberData(nameof(SystemFonts))]
    public void EveryCharacterOfTheSystemsFontsCanBeDrawn(string name)
    {
        var font = Read(SystemFont(name));
        var small = font.At(13);
        var large = font.At(200);
        var seen = 0;
        for (var character = 32; character < 0x20000; character++)
        {
            if (font.GlyphOf(character) == 0)
                continue;
            seen++;
            var glyph = small.Find(character);
            Assert.Equal(glyph.Width * glyph.Height, glyph.Coverage.Length);
            // The large one looks the same: as much of it is covered, as far as a small one can say.
            if (seen % 40 == 0)
                Assert.Equal(large.Find(character).Coverage.Sum(part => (long)part) * 13 * 13 / (200.0 * 200), glyph.Coverage.Sum(part => (long)part), tolerance: 255 * 6);
        }

        Assert.True(seen > 3000, $"{seen} characters");
        Assert.Equal(name == "mono.ttf", small.Find('i').Advance == small.Find('W').Advance);
        Assert.Equal(name == "sans.ttf", large.Kern('A', 'V') < 0);
    }

    [Fact]
    public void ADamagedFontIsNoDanger()
    {
        var whole = SystemFont("mono.ttf");
        Assert.Equal(Status.InvalidArgument, TrueTypeFont.Read([], out _));
        Assert.Equal(Status.InvalidArgument, TrueTypeFont.Read(null!, out _));
        Assert.Equal(Status.InvalidArgument, TrueTypeFont.Read(whole[..5000], out _));
        Assert.Equal(Status.InvalidArgument, TrueTypeFont.Read("OTTO and more than that"u8.ToArray(), out _));
        var random = new Random(96);
        var read = 0;
        for (var round = 0; round < 300; round++)
        {
            var file = (byte[])whole.Clone();
            // In the tables' own headers, or anywhere.
            for (var i = 0; i < 1 + (round % 200); i++)
                file[round % 3 == 0 ? random.Next(12, 316) : random.Next(file.Length)] = (byte)random.Next(256);
            read += TryAll(file, random) ? 1 : 0;
        }

        // Small ones, of which every byte matters.
        var builder = new FontBuilder();
        var square = builder.Add('a', 512, s_square);
        builder.Add('b', 512, FontBuilder.Composite((Offsets | 0x80, square, [0, 0, 0, 0x4000, -0x4000, 0]), (0, square, [2, 0])));
        builder.Pair(0, 1, 5);
        var small = builder.Build();
        for (var at = 0; at < small.Length; at++)
        {
            foreach (var value in new byte[] { 0, 1, 0x7F, 0x80, 0xFF })
            {
                var file = (byte[])small.Clone();
                file[at] = value;
                read += TryAll(file, random) ? 1 : 0;
            }
        }

        Assert.True(read > 1000, $"only {read} were read at all");

        static bool TryAll(byte[] file, Random random)
        {
            if (TrueTypeFont.Read(file, out var font) != Status.Ok)
                return false;
            var sized = font.At(random.Next(300));
            for (var i = 0; i < 20; i++)
                sized.Find(random.Next(0x3000));
            sized.Measure("aabba AV");
            return true;
        }
    }

    [Fact]
    public void AFontOfPixelsIsRead()
    {
        // Two characters of 10 by 2 pixels; the second one is also for what comes after 0xFFFF.
        byte[] file = [0x72, 0xB5, 0x4A, 0x86, 0, 0, 0, 0, 32, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0, 4, 0, 0, 0, 2, 0, 0, 0, 10, 0, 0, 0,
            0x80, 0x40, 0, 0, 0xFF, 0xC0, 0, 0x40, (byte)'?', 0xFF, .. "é😀"u8, 0xFE, (byte)'e', 0xCC, 0x81, 0xFF];
        Assert.Equal(Status.Ok, BitmapFont.Read(file, out var font));
        Assert.Equal((2, 2), (font.Ascent, font.LineHeight));
        Assert.Equal([255, 0, 0, 0, 0, 0, 0, 0, 0, 255, .. new byte[10]], font.Find('?').Coverage);
        Assert.Equal([.. Enumerable.Repeat((byte)255, 10), .. new byte[9], 255], font.Find('é').Coverage);
        Assert.Same(font.Find('é'), font.Find(0x1F600));
        // A part of a sequence only, so not there.
        Assert.Same(font.Find('?'), font.Find('e'));
        Assert.Equal(30, font.Measure("?é?"));

        // The old kind: 256 characters of 8 by 1, without a table and with one.
        byte[] old = [0x36, 0x04, 0, 1, .. Enumerable.Range(0, 256).Select(i => (byte)i)];
        Assert.Equal(Status.Ok, BitmapFont.Read(old, out font));
        Assert.Equal([0, 255, 0, 0, 0, 0, 0, 255], font.Find('A').Coverage);
        Assert.Same(font.Find('?'), font.Find(70_000));
        old[2] = 2;
        Assert.Equal(Status.Ok, BitmapFont.Read([.. old, 0xFF, 0xFF, 0xAC, 0x20, 0xFE, 0xFF, 0x41, 0, 0xFF, 0xFF], out font));
        Assert.Equal([0, 0, 0, 0, 0, 0, 0, 255], font.Find('€').Coverage);
        Assert.Equal(new byte[8], font.Find('A').Coverage);

        for (var length = 0; length < 40; length++)
            Assert.Equal(Status.InvalidArgument, BitmapFont.Read(file[..length], out _));
        for (var at = 4; at < file.Length; at++)
        {
            foreach (var value in new byte[] { 0, 1, 0x7F, 0x80, 0xFF })
            {
                var damaged = (byte[])file.Clone();
                damaged[at] = value;
                if (BitmapFont.Read(damaged, out font) == Status.Ok)
                    font.Measure("?é😀");
            }
        }
    }

    internal static TrueTypeFont Read(byte[] file)
    {
        Assert.Equal(Status.Ok, TrueTypeFont.Read(file, out var font));
        return font;
    }

    /// <summary>As build/build.sh put it there.</summary>
    internal static byte[] SystemFont(string name) => File.ReadAllBytes(Path.Combine(DriverAttributeAnalyzerTests.RepositoryRoot(), "out", "fonts", name));
}
