using System;

namespace DotKernel.Gui
{
    /// <summary>
    /// Draws into an array of pixels. Colours are 0xAARRGGBB, where 0xFF for AA is opaque; the array holds 0xRRGGBB. Nothing is drawn outside <see cref="Clip"/>, and what
    /// lies outside the picture is no error. Coordinates count from <see cref="Translate"/>'s origin.
    /// </summary>
    public sealed class Canvas
    {
        private const int CornerSteps = 4;          // samples across a pixel of a round corner, and down
        private readonly uint[] _pixels;
        private readonly int _stride;
        private int _x;
        private int _y;
        private Rect _clip;                         // in the array's coordinates

        /// <summary>One for the whole of <paramref name="pixels"/>, which has <paramref name="width"/> to a row.</summary>
        public Canvas(uint[] pixels, int width, int height)
        {
            _pixels = pixels;
            _stride = width;
            _clip = new Rect(0, 0, width, Math.Min(height, width == 0 ? 0 : pixels.Length / width));
        }

        /// <summary>What can be drawn on.</summary>
        public Rect Clip => _clip.Offset(-_x, -_y);

        /// <summary>From now on this point is 0, 0. Undone with the opposite.</summary>
        public void Translate(int x, int y)
        {
            _x += x;
            _y += y;
        }

        /// <summary>Makes the clip smaller, never larger, and gives what it was, for <see cref="Restore"/>.</summary>
        public Rect Narrow(Rect to)
        {
            var before = Clip;
            _clip = _clip.Intersect(to.Offset(_x, _y));
            return before;
        }

        /// <param name="clip">What <see cref="Narrow"/> gave, at the same origin.</param>
        public void Restore(Rect clip) => _clip = clip.Offset(_x, _y);

        public void Fill(Rect area, uint colour)
        {
            var part = area.Offset(_x, _y).Intersect(_clip);
            if (part.IsEmpty || colour >> 24 == 0)
                return;
            for (var y = part.Top; y < part.Bottom; y++)
            {
                var row = new Span<uint>(_pixels).Slice((y * _stride) + part.Left, part.Width);
                if (colour >> 24 == 0xFF)
                {
                    row.Fill(colour & 0xFFFFFF);
                    continue;
                }

                for (var x = 0; x < row.Length; x++)
                    row[x] = Blend(row[x], colour, colour >> 24);
            }
        }

        /// <summary>The edge of an area, inside it.</summary>
        public void Frame(Rect area, uint colour, int thickness = 1)
        {
            if (area.IsEmpty || thickness <= 0)
                return;
            if (thickness * 2 >= area.Width || thickness * 2 >= area.Height)
            {
                Fill(area, colour);
                return;
            }

            Fill(new Rect(area.Left, area.Top, area.Width, thickness), colour);
            Fill(new Rect(area.Left, area.Bottom - thickness, area.Width, thickness), colour);
            Fill(new Rect(area.Left, area.Top + thickness, thickness, area.Height - (2 * thickness)), colour);
            Fill(new Rect(area.Right - thickness, area.Top + thickness, thickness, area.Height - (2 * thickness)), colour);
        }

        /// <summary>A line one pixel wide, with both ends.</summary>
        public void Line(int x0, int y0, int x1, int y1, uint colour)
        {
            if (x0 == x1 || y0 == y1)
            {
                Fill(new Rect(Math.Min(x0, x1), Math.Min(y0, y1), Distance(x0, x1) + 1, Distance(y0, y1) + 1), colour);
                return;
            }

            var dx = Distance(x0, x1);
            var dy = Distance(y0, y1);
            var error = dx - dy;
            while (true)
            {
                Point(x0, y0, colour);
                if (x0 == x1 && y0 == y1)
                    return;
                var twice = 2 * error;
                if (twice > -dy)
                {
                    error -= dy;
                    x0 += x0 < x1 ? 1 : -1;
                }

                if (twice < dx)
                {
                    error += dx;
                    y0 += y0 < y1 ? 1 : -1;
                }
            }
        }

        /// <summary>A filled area with round corners, smooth at their edge.</summary>
        public void FillRound(Rect area, int radius, uint colour)
        {
            radius = Math.Min(radius, Math.Min(area.Width, area.Height) / 2);
            if (radius <= 0)
            {
                Fill(area, colour);
                return;
            }

            Fill(new Rect(area.Left + radius, area.Top, area.Width - (2 * radius), radius), colour);
            Fill(new Rect(area.Left, area.Top + radius, area.Width, area.Height - (2 * radius)), colour);
            Fill(new Rect(area.Left + radius, area.Bottom - radius, area.Width - (2 * radius), radius), colour);
            var alpha = colour >> 24;
            for (var y = 0; y < radius; y++)
            {
                for (var x = 0; x < radius; x++)
                {
                    var part = Covered(radius - x, radius - y, radius);
                    if (part == 0)
                        continue;
                    var one = (colour & 0xFFFFFF) | (alpha * part / (CornerSteps * CornerSteps) << 24);
                    Point(area.Left + x, area.Top + y, one);
                    Point(area.Right - 1 - x, area.Top + y, one);
                    Point(area.Left + x, area.Bottom - 1 - y, one);
                    Point(area.Right - 1 - x, area.Bottom - 1 - y, one);
                }
            }
        }

        /// <summary>An area with round corners and an edge of another colour.</summary>
        public void FillRound(Rect area, int radius, uint colour, uint edge)
        {
            FillRound(area, radius, edge);
            FillRound(area.Inset(1), Math.Max(0, radius - 1), colour);
        }

        public void Draw(Picture picture, int left, int top)
        {
            var part = new Rect(left + _x, top + _y, picture.Width, picture.Height).Intersect(_clip);
            for (var y = part.Top; y < part.Bottom; y++)
            {
                var from = ((y - top - _y) * picture.Width) + part.Left - left - _x;
                var to = (y * _stride) + part.Left;
                for (var x = 0; x < part.Width; x++)
                {
                    var colour = picture.Pixels[from + x];
                    _pixels[to + x] = Blend(_pixels[to + x], colour, colour >> 24);
                }
            }
        }

        /// <summary>One line of text, whose upper left corner is given.</summary>
        /// <returns>Where the next character would begin.</returns>
        public int Text(Font font, ReadOnlySpan<char> text, int left, int top, uint colour)
        {
            var x = left;
            var before = 0;
            for (var at = 0; at < text.Length;)
            {
                var character = Font.CharacterAt(text, ref at);
                x += font.Kern(before, character);
                var glyph = font.Find(character);
                Draw(glyph, x, top + font.Ascent, colour);
                x += glyph.Advance;
                before = character;
            }

            return x;
        }

        internal static uint Blend(uint below, uint colour, uint alpha)
        {
            if (alpha == 0xFF)
                return colour & 0xFFFFFF;
            if (alpha == 0)
                return below;
            return Mix(below >> 16 & 0xFF, colour >> 16 & 0xFF, alpha) << 16 | Mix(below >> 8 & 0xFF, colour >> 8 & 0xFF, alpha) << 8 | Mix(below & 0xFF, colour & 0xFF, alpha);
        }

        // Rounded division by 255, right for all that can come.
        private static uint Mix(uint below, uint above, uint alpha)
        {
            var sum = (above * alpha) + (below * (0xFF - alpha)) + 128;
            return (sum + (sum >> 8)) >> 8;
        }

        private void Draw(Glyph glyph, int x, int baseline, uint colour)
        {
            var left = x + glyph.Left + _x;
            var top = baseline - glyph.Top + _y;
            var part = new Rect(left, top, glyph.Width, glyph.Height).Intersect(_clip);
            var alpha = colour >> 24;
            for (var row = part.Top; row < part.Bottom; row++)
            {
                var from = ((row - top) * glyph.Width) + part.Left - left;
                var to = (row * _stride) + part.Left;
                for (var i = 0; i < part.Width; i++)
                {
                    uint covered = glyph.Coverage[from + i];
                    if (covered != 0)
                        _pixels[to + i] = Blend(_pixels[to + i], colour, alpha == 0xFF ? covered : Mix(0, covered, alpha));
                }
            }
        }

        private void Point(int x, int y, uint colour)
        {
            x += _x;
            y += _y;
            if (_clip.Contains(x, y))
                _pixels[(y * _stride) + x] = Blend(_pixels[(y * _stride) + x], colour, colour >> 24);
        }

        // How many samples of the pixel that ends this far from the corner's centre lie in the circle.
        private static uint Covered(int x, int y, int radius)
        {
            var count = 0u;
            const int scale = 2 * CornerSteps;
            var limit = (long)radius * scale * radius * scale;
            for (var i = 1; i < scale; i += 2)
            {
                for (var j = 1; j < scale; j += 2)
                {
                    long dx = (x * scale) - i;
                    long dy = (y * scale) - j;
                    if ((dx * dx) + (dy * dy) <= limit)
                        count++;
                }
            }

            return count;
        }

        private static int Distance(int a, int b) => a < b ? b - a : a - b;
    }
}
