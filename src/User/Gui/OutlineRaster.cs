using System;

namespace DotKernel.Gui
{
    /// <summary>
    /// Works out how much of each pixel a closed outline covers, exactly but for rounding to 1/256 of a pixel. Each line adds, in every row that it crosses, its height there to
    /// the pixels right of it, and a part of that to the pixel it goes through; the sum along a row is what is covered. Whole numbers only.
    /// </summary>
    internal sealed class OutlineRaster
    {
        /// <summary>A pixel in the coordinates of lines.</summary>
        internal const int One = 256;
        private const int Full = One * One * 2;     // what a pixel sums up to when all of it is covered
        private const int MostSteps = 32;

        private readonly int[] _sums;               // one more to a row than it has pixels
        private readonly int _width;
        private readonly int _height;

        /// <summary>All of the outline has to be inside.</summary>
        public OutlineRaster(int width, int height)
        {
            _width = width;
            _height = height;
            _sums = new int[(width + 1) * height];
        }

        public void Line(int x0, int y0, int x1, int y1)
        {
            if (y0 == y1)
                return;
            var isDown = y0 < y1;
            if (!isDown)
            {
                var x = x0;
                x0 = x1;
                x1 = x;
                var y = y0;
                y0 = y1;
                y1 = y;
            }

            var from = x0;
            for (var at = y0; at < y1;)
            {
                var row = at / One;
                var next = Math.Min(y1, (row + 1) * One);
                var to = next == y1 ? x1 : x0 + (int)((long)(x1 - x0) * (next - y0) / (y1 - y0));
                Across(row * (_width + 1), from, to, isDown ? next - at : at - next);
                from = to;
                at = next;
            }
        }

        /// <summary>A curve from one point to another, drawn towards a third, as TrueType has them.</summary>
        public void Curve(int x0, int y0, int cx, int cy, int x1, int y1)
        {
            // Lines miss it by a quarter of this at most, divided by the square of their number.
            var bend = Math.Max(Size(x0 - (2 * cx) + x1), Size(y0 - (2 * cy) + y1));
            var steps = 1;
            while (steps < MostSteps && bend / (4 * steps * steps) > One / 16)
                steps++;
            var fromX = x0;
            var fromY = y0;
            for (var i = 1; i <= steps; i++)
            {
                long left = steps - i;
                long square = steps * steps;
                var x = i == steps ? x1 : (int)(((left * left * x0) + (2 * left * i * cx) + ((long)i * i * x1)) / square);
                var y = i == steps ? y1 : (int)(((left * left * y0) + (2 * left * i * cy) + ((long)i * i * y1)) / square);
                Line(fromX, fromY, x, y);
                fromX = x;
                fromY = y;
            }
        }

        public byte[] Finish()
        {
            var coverage = new byte[_width * _height];
            for (var y = 0; y < _height; y++)
            {
                var sum = 0;
                for (var x = 0; x < _width; x++)
                {
                    sum += _sums[(y * (_width + 1)) + x];
                    // Which way round it goes does not matter, nor that two parts of it overlap.
                    coverage[(y * _width) + x] = (byte)(((long)Math.Min(Size(sum), Full) * 255 + (Full / 2)) / Full);
                }
            }

            return coverage;
        }

        // The part of a line inside one row: from x to x, and how high it is, negative upwards.
        private void Across(int row, int x0, int x1, int height)
        {
            var isLeft = x1 < x0;
            var from = isLeft ? x1 : x0;
            var to = isLeft ? x0 : x1;
            var length = to - from;
            var done = 0;
            for (var x = from; ;)
            {
                var pixel = x / One;
                var next = Math.Min(to, (pixel + 1) * One);
                var upTo = next == to ? height : (int)((long)height * (next - from) / length);
                var part = upTo - done;
                var passed = part * (x + next - (2 * pixel * One));
                _sums[row + pixel] += (part * 2 * One) - passed;
                // On the right edge nothing is passed.
                if (pixel < _width)
                    _sums[row + pixel + 1] += passed;
                done = upTo;
                x = next;
                if (x == to)
                    return;
            }
        }

        private static int Size(int value) => value < 0 ? -value : value;
    }
}
