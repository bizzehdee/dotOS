using DotKernel.DisplaySubsystem;
using Xunit;

namespace DotKernel.Tests.Analyzers.Display;

/// <summary>The compositor (#94) against a model that draws the whole picture again after each change, pixel by pixel.</summary>
public sealed class CompositorTests
{
    private const int Width = 97;
    private const int Height = 61;

    [Fact]
    public void TheScreenIsAlwaysWhatDrawingEverythingWouldGive()
    {
        for (var seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed);
            var screen = new Screen();
            var compositor = new Compositor(screen);
            var surfaces = new List<(Surface Surface, Picture Picture)>();
            Picture? pointer = null;
            var pointerArea = default(Area);
            for (var step = 0; step < 60; step++)
            {
                for (var changes = random.Next(1, 4); changes > 0; changes--)
                {
                    var which = surfaces.Count == 0 ? 0 : random.Next(surfaces.Count);
                    switch (random.Next(9))
                    {
                        case 0 when surfaces.Count < 8:
                            var picture = new Picture(random, random.Next(1, 70), random.Next(1, 50));
                            var surface = new Surface(picture, random.Next(-30, Width), random.Next(-30, Height), picture.Width, picture.Height, random.Next(2) == 0);
                            compositor.Add(surface);
                            surfaces.Add((surface, picture));
                            break;
                        case 1 when surfaces.Count != 0:
                            compositor.Remove(surfaces[which].Surface);
                            surfaces.RemoveAt(which);
                            break;
                        case 7 when surfaces.Count != 0:
                            compositor.Lower(surfaces[which].Surface);
                            var lowered = surfaces[which];
                            surfaces.RemoveAt(which);
                            surfaces.Insert(0, lowered);
                            break;
                        case 8 when random.Next(10) == 0:
                            screen = new Screen();
                            compositor.Use(screen);
                            break;
                        case 2 when surfaces.Count != 0:
                            compositor.Move(surfaces[which].Surface, random.Next(-60, Width + 5), random.Next(-60, Height + 5));
                            break;
                        case 3 when surfaces.Count != 0:
                            compositor.Raise(surfaces[which].Surface);
                            surfaces.Add(surfaces[which]);
                            surfaces.RemoveAt(which);
                            break;
                        case 4 or 5 when surfaces.Count != 0:
                            compositor.Changed(surfaces[which].Surface, surfaces[which].Picture.Change(random));
                            break;
                        default:
                            pointer = random.Next(5) == 0 ? null : new Picture(random, random.Next(1, 20), random.Next(1, 20));
                            var (x, y) = (random.Next(-19, Width + 1), random.Next(-19, Height + 1));
                            pointerArea = pointer == null ? default : new Area(x, y, x + pointer.Width, y + pointer.Height);
                            compositor.SetPointer(pointer, pointerArea);
                            break;
                    }
                }

                compositor.Draw();
                Assert.False(compositor.HasDamage);
                Assert.Equal(Model(surfaces, pointer, pointerArea), screen.Pixels);
            }
        }
    }

    [Fact]
    public void OnlyWhatChangedIsWritten()
    {
        var screen = new Screen();
        var compositor = new Compositor(screen);
        var picture = new Picture(new Random(1), 40, 30);
        var surface = new Surface(picture, 10, 10, 40, 30, true);
        compositor.Add(surface);
        compositor.Draw();
        screen.Written = 0;
        compositor.Draw();
        Assert.Equal(0, screen.Written);
        compositor.Changed(surface, new Area(5, 5, 8, 7));
        compositor.Draw();
        Assert.Equal(6, screen.Written);
        compositor.Changed(surface, new Area(39, 29, 1000, 1000));
        compositor.Changed(surface, new Area(-5, -5, 0, 0));
        compositor.Draw();
        Assert.Equal(7, screen.Written);
        compositor.Remove(surface);
        compositor.Changed(surface, new Area(0, 0, 40, 30));
        compositor.Move(surface, 0, 0);
        compositor.Raise(surface);
        compositor.Draw();
        Assert.Equal(7 + 1200, screen.Written);
    }

    [Fact]
    public void WhatIsHiddenIsNotAskedFor()
    {
        var compositor = new Compositor(new Screen());
        var hidden = new Picture(new Random(1), 20, 20);
        compositor.Add(new Surface(hidden, 5, 5, 20, 20, true));
        compositor.Add(new Surface(new Picture(new Random(2), Width, Height), 0, 0, Width, Height, true));
        compositor.Draw();
        Assert.Equal(0, hidden.Asked);
    }

    [Fact]
    public void TheHighestAtAPointIsHitAndTheFocusFollowsTheOrder()
    {
        var compositor = new Compositor(new Screen());
        var background = Make(0, 0, Width, Height, false);
        var first = Make(10, 10, 20, 20, true);
        var second = Make(20, 20, 20, 20, true);
        compositor.Add(background);
        Assert.Null(compositor.Focus);
        compositor.Add(first);
        compositor.Add(second);
        Assert.Same(second, compositor.Focus);
        Assert.Same(second, compositor.At(25, 25));
        Assert.Same(first, compositor.At(19, 19));
        Assert.Same(second, compositor.At(39, 39));
        Assert.Same(background, compositor.At(40, 40));
        Assert.Null(compositor.At(Width, 0));
        Assert.Null(compositor.At(-1, 5));
        compositor.Raise(first);
        Assert.Same(first, compositor.Focus);
        Assert.Same(first, compositor.At(25, 25));
        compositor.Remove(second);
        Assert.Same(first, compositor.Focus);
        compositor.Remove(first);
        Assert.Null(compositor.Focus);

        Surface Make(int x, int y, int width, int height, bool takesFocus) =>
            new(new Picture(new Random(3), width, height), x, y, width, height, true) { TakesFocus = takesFocus };
    }

    [Fact]
    public void BlendingIsRoundedRightAndNeverRunsIntoTheNextColour()
    {
        for (uint alpha = 0; alpha < 256; alpha++)
        {
            for (uint below = 0; below < 256; below++)
            {
                var result = Compositor.Over(alpha << 24, below * 0x01010101);
                var expected = (uint)Math.Round(below * (255 - alpha) / 255.0, MidpointRounding.AwayFromZero);
                Assert.Equal((expected, expected, expected), (result & 0xFF, result >> 8 & 0xFF, result >> 16 & 0xFF));
            }
        }

        // Colours that are more than the alpha.
        Assert.Equal(0xFFFFFFFFu, Compositor.Over(0x01FFFFFF, 0xFFFFFFFF));
        Assert.Equal(0xFFFF00FFu, Compositor.Over(0x01FF00FF, 0xFFFF00FF));
        Assert.Equal(0xFF00FF00u, Compositor.Over(0x0100FF00, 0xFF00FF00));
    }

    [Fact]
    public void DamageCoversAllThatWasAddedAndStaysSmall()
    {
        for (var seed = 0; seed < 2000; seed++)
        {
            var random = new Random(seed);
            var damage = new Damage(new Area(0, 0, Width, Height));
            var added = new bool[Width * Height];
            for (var i = random.Next(1, 60); i > 0; i--)
            {
                var (x, y) = (random.Next(-20, Width + 5), random.Next(-20, Height + 5));
                var area = new Area(x, y, x + random.Next(0, 30), y + random.Next(0, 30));
                damage.Add(area);
                Mark(added, area);
            }

            Assert.InRange(damage.Count, 0, Damage.MaxAreas);
            var covered = new bool[Width * Height];
            for (var i = 0; i < damage.Count; i++)
            {
                Assert.False(damage[i].IsEmpty);
                Assert.True(new Area(0, 0, Width, Height).Contains(damage[i]));
                Mark(covered, damage[i]);
            }

            for (var i = 0; i < added.Length; i++)
                Assert.True(covered[i] || !added[i]);
        }

        static void Mark(bool[] map, Area area)
        {
            for (var y = Math.Max(0, area.Top); y < Math.Min(Height, area.Bottom); y++)
            {
                for (var x = Math.Max(0, area.Left); x < Math.Min(Width, area.Right); x++)
                    map[y * Width + x] = true;
            }
        }
    }

    private static uint[] Model(List<(Surface Surface, Picture Picture)> surfaces, Picture? pointer, Area pointerArea)
    {
        var pixels = new uint[Width * Height];
        foreach (var (surface, picture) in surfaces)
            Lay(picture, surface.Area, surface.IsOpaque);
        if (pointer != null)
            Lay(pointer, pointerArea, false);
        return pixels;

        void Lay(Picture picture, Area area, bool isOpaque)
        {
            for (var y = 0; y < Height; y++)
            {
                for (var x = 0; x < Width; x++)
                {
                    if (!area.Contains(x, y))
                        continue;
                    var top = picture.Pixels[(y - area.Top) * picture.Width + x - area.Left];
                    pixels[y * Width + x] = isOpaque ? top : Compositor.Over(top, pixels[y * Width + x]);
                }
            }
        }
    }

    private sealed class Picture : IPixels
    {
        public Picture(Random random, int width, int height)
        {
            (Width, Height) = (width, height);
            Pixels = new uint[width * height];
            Fill(random, new Area(0, 0, width, height));
        }

        public int Width { get; }

        public int Height { get; }

        public uint[] Pixels { get; }

        public int Asked { get; private set; }

        public Area Change(Random random)
        {
            var (x, y) = (random.Next(Width), random.Next(Height));
            var area = new Area(x, y, random.Next(x, Width) + 1, random.Next(y, Height) + 1);
            Fill(random, area);
            return area;
        }

        public void CopyRow(int x, int y, Span<uint> into)
        {
            Assert.True(x >= 0 && y >= 0 && y < Height && into.Length != 0 && x + into.Length <= Width);
            Asked++;
            Pixels.AsSpan(y * Width + x, into.Length).CopyTo(into);
        }

        private void Fill(Random random, Area area)
        {
            for (var y = area.Top; y < area.Bottom; y++)
            {
                for (var x = area.Left; x < area.Right; x++)
                    Pixels[y * Width + x] = random.Next(4) switch { 0 => 0, 1 => 0xFF000000 | (uint)random.Next(1 << 24), _ => (uint)random.NextInt64(1L << 32) };
            }
        }
    }

    private sealed class Screen : IScreen
    {
        public int Width => CompositorTests.Width;

        public int Height => CompositorTests.Height;

        public uint[] Pixels { get; } = new uint[CompositorTests.Width * CompositorTests.Height];

        public int Written { get; set; }

        public void WriteRow(int x, int y, ReadOnlySpan<uint> pixels)
        {
            Assert.True(x >= 0 && y >= 0 && y < Height && pixels.Length != 0 && x + pixels.Length <= Width);
            Written += pixels.Length;
            pixels.CopyTo(Pixels.AsSpan(y * Width + x));
        }
    }
}
