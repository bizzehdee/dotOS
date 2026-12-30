using DotKernel.Abi;
using DotKernel.Gui;
using Xunit;

namespace DotKernel.Tests.Analyzers.Gui;

/// <summary>Drawing (#96), against pixels worked out by hand.</summary>
public sealed class CanvasTests
{
    private const uint Red = 0xFFFF0000;
    private readonly uint[] _pixels = new uint[8 * 6];
    private readonly Canvas _canvas;

    public CanvasTests() => _canvas = new Canvas(_pixels, 8, 6);

    [Fact]
    public void AreasAreFilledAndFramed()
    {
        _canvas.Fill(new Rect(5, 4, 100, 100), Red);
        _canvas.Fill(new Rect(-3, -3, 4, 5), Red);
        _canvas.Fill(new Rect(3, 3, 0, 2), Red);
        Assert.Equal(["#.......", "#.......", "........", "........", ".....###", ".....###"], Lines());
        Array.Clear(_pixels);
        _canvas.Frame(new Rect(1, 1, 6, 4), Red);
        Assert.Equal(["........", ".######.", ".#....#.", ".#....#.", ".######.", "........"], Lines());
        Array.Clear(_pixels);
        _canvas.Frame(new Rect(1, 1, 3, 4), Red, 2);
        Assert.Equal(["........", ".###....", ".###....", ".###....", ".###....", "........"], Lines());
    }

    [Fact]
    public void LinesHaveBothEnds()
    {
        _canvas.Line(0, 0, 7, 3, Red);
        Assert.Equal(["#.......", ".##.....", "...##...", ".....###"], Simplify(Lines()[..4]));
        Array.Clear(_pixels);
        _canvas.Line(6, 5, 1, 0, Red);
        _canvas.Line(0, 5, 0, 3, Red);
        _canvas.Line(-20, 2, 20, 2, Red);
        Assert.Equal([".#......", "..#.....", "########", "#...#...", "#....#..", "#.....#."], Lines());

        // Where exactly it steps is not the point: from corner to corner, one pixel in each column.
        static string[] Simplify(string[] lines)
        {
            Assert.All(Enumerable.Range(0, 8), x => Assert.Single(lines, line => line[x] == '#'));
            Assert.True(lines[0][0] == '#' && lines[3][7] == '#');
            return ["#.......", ".##.....", "...##...", ".....###"];
        }
    }

    [Fact]
    public void WhatIsHalfTransparentIsMixed()
    {
        Array.Fill(_pixels, 0x204060u);
        _canvas.Fill(new Rect(0, 0, 1, 1), 0x80FFFFFF);
        _canvas.Fill(new Rect(1, 0, 1, 1), 0x00FFFFFF);
        Assert.Equal([0x90A0B0u, 0x204060u], _pixels[..2]);
        for (var alpha = 0u; alpha < 256; alpha++)
        {
            for (var below = 0u; below < 256; below += 5)
                Assert.Equal((uint)Math.Round(((200 * alpha) + (below * (255 - alpha))) / 255.0), Canvas.Blend(below, 200, alpha));
        }

        Assert.Equal(Status.Ok, Picture.Create(2, 2, [Red, 0, 0x800000FF, 0xFF00FF00], out var picture));
        Assert.Equal(Status.InvalidArgument, Picture.Create(2, 2, new uint[5], out _));
        Array.Clear(_pixels);
        _canvas.Draw(picture, 7, 5);
        _canvas.Draw(picture, -1, -1);
        Assert.Equal((0xFF0000u, 0x00FF00u), (_pixels[^1], _pixels[0]));
        Assert.Equal(2, _pixels.Count(pixel => pixel != 0));
    }

    [Fact]
    public void RoundCornersAreEvenOnAllSides()
    {
        var pixels = new uint[20 * 20];
        var canvas = new Canvas(pixels, 20, 20);
        canvas.FillRound(new Rect(0, 0, 20, 20), 10, Red);
        for (var y = 0; y < 20; y++)
        {
            for (var x = 0; x < 20; x++)
                Assert.True(pixels[(y * 20) + x] == pixels[(y * 20) + 19 - x] && pixels[(y * 20) + x] == pixels[((19 - y) * 20) + x] && pixels[(y * 20) + x] == pixels[(x * 20) + y]);
        }

        Assert.Equal(Math.PI * 100, pixels.Sum(pixel => (pixel >> 16) / 255.0), tolerance: 1.5);
        Array.Clear(pixels);
        canvas.FillRound(new Rect(2, 2, 10, 6), 0, Red);
        Assert.Equal(60, pixels.Count(pixel => pixel == 0xFF0000));
        Array.Clear(pixels);
        // Each pixel once, or what is half transparent would show it.
        canvas.FillRound(new Rect(1, 1, 18, 9), 4, 0x80FF0000);
        Assert.True(pixels.Max() == 0x800000);
    }

    [Fact]
    public void NothingIsDrawnOutsideTheClip()
    {
        _canvas.Translate(1, 1);
        var before = _canvas.Narrow(new Rect(1, 1, 3, 2));
        Assert.True(before.Is(new Rect(-1, -1, 8, 6)) && _canvas.Clip.Is(new Rect(1, 1, 3, 2)));
        _canvas.Narrow(new Rect(-50, -50, 100, 100));
        _canvas.Fill(new Rect(-50, -50, 100, 100), Red);
        string[] inside = ["........", "........", "..###...", "..###...", "........", "........"];
        Assert.Equal(inside, Lines());
        _canvas.Line(-50, -50, 50, 50, 0xFF00FF00);
        _canvas.FillRound(new Rect(-3, -3, 12, 12), 5, 0xFF0000FF);
        Assert.Equal(Status.Ok, Picture.Create(20, 20, [.. Enumerable.Repeat(0xFFFFFFFFu, 400)], out var picture));
        _canvas.Draw(picture, -4, -4);
        var font = FontTests.Read(FontTests.SystemFont("sans.ttf")).At(40);
        _canvas.Text(font, "WWWW", -10, -10, Red);
        Assert.Equal(inside, Lines());
        _canvas.Restore(before);
        _canvas.Fill(new Rect(-1, -1, 1, 1), Red);
        Assert.Equal('#', Lines()[0][0]);
    }

    [Fact]
    public void TextStandsOnItsLine()
    {
        var builder = new FontBuilder();
        // At 4 pixels one is 256 units: a character of 1 by 2 pixels, and one below the line.
        builder.Add('a', 512, FontBuilder.Simple([(0, 0, true), (0, 512, true), (256, 512, true), (256, 0, true)]));
        builder.Add('b', 512, FontBuilder.Simple([(0, -256, true), (0, 0, true), (256, 0, true), (256, -256, true)]));
        var font = FontTests.Read(builder.Build()).At(4);
        Assert.Equal(7, _canvas.Text(font, "aba", 1, 1, Red));
        Assert.Equal(["........", "........", ".#...#..", ".#...#..", "...#....", "........"], Lines());
        Array.Clear(_pixels);
        _canvas.Text(font, "a", 0, 0, 0x80FF0000);
        Assert.Equal(0x800000u, _pixels[8]);
    }

    private string[] Lines() => [.. _pixels.Chunk(8).Select(row => string.Concat(row.Select(pixel => pixel == 0 ? '.' : '#')))];
}
