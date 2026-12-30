using System;
using System.Collections.Generic;
using DotKernel.Abi;

namespace DotKernel.Gui
{
    /// <summary>
    /// A TrueType font file: outlines of <c>glyf</c>, characters of <c>cmap</c> (formats 4 and 12), widths of <c>hmtx</c> and pairs of <c>kern</c>. Its instructions for small
    /// sizes are not followed. The file is not trusted: reading outside a table gives 0, and what one character may cost is bounded.
    /// </summary>
    public sealed class TrueTypeFont
    {
        public const int MinPixels = 4;
        public const int MaxPixels = 256;

        private const int MaxPoints = 10_000;       // of one character; DejaVu has 852
        private const int MaxParts = 64;
        private const int MaxDepth = 6;
        private const int MaxSide = 1024;           // pixels of one character
        private const int MaxCoordinate = 1 << 20;  // in the font's units
        private const int Whole = 1 << 14;          // 1 in the numbers of a part's scale

        private readonly byte[] _file;
        private Table _head;
        private Table _hhea;
        private Table _hmtx;
        private Table _maxp;
        private Table _loca;
        private Table _glyf;
        private Table _cmap;
        private Table _kern;
        private int _characters;                    // where in cmap the subtable is
        private bool _isLongMap;                    // of format 12
        private int _pairs;                         // where in kern they begin
        private int _pairCount;

        private TrueTypeFont(byte[] file) => _file = file;

        internal int UnitsPerEm { get; private set; }

        internal int GlyphCount { get; private set; }

        /// <summary><see cref="Status.InvalidArgument"/> for what is no such font, or lacks a table that it takes.</summary>
        public static Status Read(byte[] file, out TrueTypeFont font)
        {
            font = null;
            if (file == null)
                return Status.InvalidArgument;
            var made = new TrueTypeFont(file);
            if (!made.FindTables() || !made.FindCharacters())
                return Status.InvalidArgument;
            made.FindPairs();
            font = made;
            return Status.Ok;
        }

        /// <summary>The font in one size, in pixels from the bottom of a <c>p</c> to the top of an <c>h</c>, or a little more.</summary>
        public Font At(int pixels) => new Sized(this, Math.Min(MaxPixels, Math.Max(MinPixels, pixels)));

        internal int GlyphOf(int character)
        {
            if (_isLongMap)
            {
                var groups = Long(_cmap, _characters + 12);
                for (long i = 0, at = _characters + 16; i < groups && at + 12 <= _cmap.Length; i++, at += 12)
                {
                    if (character >= Long(_cmap, at) && character <= Long(_cmap, at + 4))
                        return Known(Long(_cmap, at + 8) + character - Long(_cmap, at));
                }

                return 0;
            }

            if (character > 0xFFFF)
                return 0;
            var segments = Short(_cmap, _characters + 6) / 2;
            var ends = _characters + 14;
            for (var i = 0; i < segments; i++)
            {
                if (character > Short(_cmap, ends + (2 * i)))
                    continue;
                var start = Short(_cmap, ends + 2 + (2 * (segments + i)));
                if (character < start)
                    return 0;
                var delta = Short(_cmap, ends + 2 + (2 * ((2 * segments) + i)));
                var place = ends + 2 + (2 * ((3 * segments) + i));
                var offset = Short(_cmap, place);
                if (offset == 0)
                    return Known((character + delta) & 0xFFFF);
                var glyph = Short(_cmap, place + offset + (2 * (character - start)));
                return glyph == 0 ? 0 : Known((glyph + delta) & 0xFFFF);
            }

            return 0;
        }

        internal int KernOf(int left, int right)
        {
            var wanted = ((long)left << 16) | (uint)right;
            var low = 0;
            var high = _pairCount;
            while (low < high)
            {
                var middle = (low + high) / 2;
                var pair = Long(_kern, _pairs + (6 * middle));
                if (pair == wanted)
                    return Signed(_kern, _pairs + (6 * middle) + 4);
                if (pair < wanted)
                    low = middle + 1;
                else
                    high = middle;
            }

            return 0;
        }

        private int Known(long glyph) => glyph < GlyphCount ? (int)glyph : 0;

        private bool FindTables()
        {
            var all = new Table(0, _file.Length);
            var version = Long(all, 0);
            if (version != 0x00010000 && version != 0x74727565)         // or "true"
                return false;
            var count = Short(all, 4);
            for (var i = 0; i < count; i++)
            {
                var entry = 12 + (16 * i);
                var offset = Long(all, entry + 8);
                var length = Long(all, entry + 12);
                if (entry + 16 > _file.Length || offset + length > _file.Length)
                    return false;
                var table = new Table((int)offset, (int)length);
                switch (Long(all, entry))
                {
                    case 0x68656164: _head = table; break;
                    case 0x68686561: _hhea = table; break;
                    case 0x686D7478: _hmtx = table; break;
                    case 0x6D617870: _maxp = table; break;
                    case 0x6C6F6361: _loca = table; break;
                    case 0x676C7966: _glyf = table; break;
                    case 0x636D6170: _cmap = table; break;
                    case 0x6B65726E: _kern = table; break;
                }
            }

            UnitsPerEm = Short(_head, 18);
            GlyphCount = Short(_maxp, 4);
            var widths = Short(_hhea, 34);
            return Long(_head, 12) == 0x5F0F3CF5 && UnitsPerEm >= 16 && UnitsPerEm <= 16384 && GlyphCount > 0 && widths > 0 && widths <= GlyphCount
                && _hmtx.Length >= 4 * widths && _loca.Length >= (GlyphCount + 1) * (Short(_head, 50) == 0 ? 2 : 4) && _glyf.Length > 0;
        }

        // All of Unicode if the font has it, else its first 65,536 characters.
        private bool FindCharacters()
        {
            var count = Short(_cmap, 2);
            var isFound = false;
            for (var i = 0; i < count && !_isLongMap; i++)
            {
                var platform = Short(_cmap, 4 + (8 * i));
                var encoding = Short(_cmap, 6 + (8 * i));
                var offset = Long(_cmap, 8 + (8 * i));
                if (offset >= _cmap.Length || !(platform == 0 || (platform == 3 && encoding is 1 or 10)))
                    continue;
                var format = Short(_cmap, offset);
                if (format != 4 && format != 12)
                    continue;
                _characters = (int)offset;
                _isLongMap = format == 12;
                isFound = true;
            }

            return isFound;
        }

        private void FindPairs()
        {
            // One table of pairs, for lines from left to right, as Windows takes them.
            if (Short(_kern, 0) != 0 || Short(_kern, 2) == 0 || Short(_kern, 8) != 1)
                return;
            _pairs = 18;
            _pairCount = Math.Max(0, Math.Min(Short(_kern, 10), (_kern.Length - _pairs) / 6));
        }

        private int Short(Table table, long at)
        {
            if (at < 0 || at + 2 > table.Length)
                return 0;
            var place = table.Offset + (int)at;
            return _file[place] << 8 | _file[place + 1];
        }

        private int Signed(Table table, long at) => (short)Short(table, at);

        private long Long(Table table, long at) => at < 0 || at + 4 > table.Length ? 0 : ((long)Short(table, at) << 16) | (uint)Short(table, at + 2);

        private int Byte(Table table, long at) => at < 0 || at >= table.Length ? 0 : _file[table.Offset + (int)at];

        // Where a glyph's data is, without bytes for one that is empty or lies outside.
        private Table DataOf(int glyph)
        {
            var isShort = Short(_head, 50) == 0;
            var from = isShort ? 2L * Short(_loca, 2 * glyph) : Long(_loca, 4L * glyph);
            var to = isShort ? 2L * Short(_loca, (2 * glyph) + 2) : Long(_loca, (4L * glyph) + 4);
            return glyph >= GlyphCount || from >= to || to > _glyf.Length ? default : new Table(_glyf.Offset + (int)from, (int)(to - from));
        }

        private int WidthOf(int glyph) => Short(_hmtx, 4L * Math.Min(glyph, Short(_hhea, 34) - 1));

        private readonly struct Table
        {
            public Table(int offset, int length)
            {
                Offset = offset;
                Length = length;
            }

            public int Offset { get; }

            public int Length { get; }
        }

        // The points of one character in the font's units, with y upwards.
        private sealed class Outline
        {
            private readonly TrueTypeFont _font;
            private int _parts;

            public Outline(TrueTypeFont font) => _font = font;

            public List<int> X { get; } = new List<int>();

            public List<int> Y { get; } = new List<int>();

            public List<bool> IsOnCurve { get; } = new List<bool>();

            /// <summary>The place after each contour's last point.</summary>
            public List<int> Ends { get; } = new List<int>();

            /// <summary>Whose width counts: one part's, when it says so.</summary>
            public int WidthFrom { get; private set; }

            /// <summary>False when the data is damaged or too much.</summary>
            public bool Add(int glyph, int depth)
            {
                if (depth == 0)
                    WidthFrom = glyph;
                var data = _font.DataOf(glyph);
                if (data.Length < 10)
                    return data.Length == 0;
                var contours = _font.Signed(data, 0);
                return contours >= 0 ? AddSimple(data, contours) : AddParts(data, depth);
            }

            private bool AddSimple(Table data, int contours)
            {
                var first = X.Count;
                var count = 0;
                for (var i = 0; i < contours; i++)
                {
                    var end = _font.Short(data, 10 + (2 * i)) + 1;
                    if (end <= count || first + end > MaxPoints)
                        return false;
                    count = end;
                    Ends.Add(first + end);
                }

                long at = 10 + (2 * contours);
                at += 2 + _font.Short(data, at);
                var flags = new byte[count];
                for (var i = 0; i < count;)
                {
                    if (at >= data.Length)
                        return false;
                    var flag = (byte)_font.Byte(data, at++);
                    var times = (flag & 8) != 0 ? _font.Byte(data, at++) + 1 : 1;
                    for (; times > 0 && i < count; times--)
                        flags[i++] = flag;
                }

                for (var i = 0; i < count; i++)
                    IsOnCurve.Add((flags[i] & 1) != 0);
                return AddCoordinates(data, flags, 2, 16, X, ref at) && AddCoordinates(data, flags, 4, 32, Y, ref at);
            }

            // Each one counts from the one before. It has one byte and its sign in the flag, or two bytes, or none when it is the same.
            private bool AddCoordinates(Table data, byte[] flags, int isByte, int isSame, List<int> to, ref long at)
            {
                var value = 0;
                for (var i = 0; i < flags.Length; i++)
                {
                    if ((flags[i] & isByte) != 0)
                    {
                        var by = _font.Byte(data, at++);
                        value += (flags[i] & isSame) != 0 ? by : -by;
                    }
                    else if ((flags[i] & isSame) == 0)
                    {
                        value += _font.Signed(data, at);
                        at += 2;
                    }

                    if (value < -MaxCoordinate || value > MaxCoordinate)
                        return false;
                    to.Add(value);
                }

                return at <= data.Length;
            }

            private bool AddParts(Table data, int depth)
            {
                if (depth >= MaxDepth)
                    return false;
                var start = X.Count;
                long at = 10;
                int flags;
                do
                {
                    if (++_parts > MaxParts || at + 4 > data.Length)
                        return false;
                    flags = _font.Short(data, at);
                    var glyph = _font.Short(data, at + 2);
                    at += 4;
                    var areOffsets = (flags & 2) != 0;
                    var isWide = (flags & 1) != 0;
                    int one;
                    int two;
                    if (areOffsets)
                    {
                        one = isWide ? _font.Signed(data, at) : (sbyte)_font.Byte(data, at);
                        two = isWide ? _font.Signed(data, at + 2) : (sbyte)_font.Byte(data, at + 1);
                    }
                    else
                    {
                        one = isWide ? _font.Short(data, at) : _font.Byte(data, at);
                        two = isWide ? _font.Short(data, at + 2) : _font.Byte(data, at + 1);
                    }

                    at += isWide ? 4 : 2;
                    var xx = Whole;
                    var xy = 0;
                    var yx = 0;
                    var yy = Whole;
                    if ((flags & 0x08) != 0)
                    {
                        xx = yy = _font.Signed(data, at);
                        at += 2;
                    }
                    else if ((flags & 0x40) != 0)
                    {
                        xx = _font.Signed(data, at);
                        yy = _font.Signed(data, at + 2);
                        at += 4;
                    }
                    else if ((flags & 0x80) != 0)
                    {
                        xx = _font.Signed(data, at);
                        xy = _font.Signed(data, at + 2);
                        yx = _font.Signed(data, at + 4);
                        yy = _font.Signed(data, at + 6);
                        at += 8;
                    }

                    var first = X.Count;
                    if (!Add(glyph, depth + 1))
                        return false;
                    for (var i = first; i < X.Count; i++)
                        Turn(i, xx, xy, yx, yy);
                    var dx = one;
                    var dy = two;
                    if (!areOffsets)
                    {
                        // A point of this part comes to lie on one of those before it.
                        if (start + one >= first || first + two >= X.Count)
                            return false;
                        dx = X[start + one] - X[first + two];
                        dy = Y[start + one] - Y[first + two];
                    }
                    else if ((flags & 0x1800) == 0x0800)
                    {
                        dx = (int)((((long)xx * one) + ((long)yx * two)) / Whole);
                        dy = (int)((((long)xy * one) + ((long)yy * two)) / Whole);
                    }

                    for (var i = first; i < X.Count; i++)
                    {
                        X[i] += dx;
                        Y[i] += dy;
                        if (X[i] < -MaxCoordinate || X[i] > MaxCoordinate || Y[i] < -MaxCoordinate || Y[i] > MaxCoordinate)
                            return false;
                    }

                    if ((flags & 0x200) != 0 && depth == 0)
                        WidthFrom = glyph;
                }
                while ((flags & 0x20) != 0);
                return true;
            }

            private void Turn(int point, int xx, int xy, int yx, int yy)
            {
                if (xx == Whole && yy == Whole && xy == 0 && yx == 0)
                    return;
                long x = X[point];
                long y = Y[point];
                X[point] = (int)(((xx * x) + (yx * y)) / Whole);
                Y[point] = (int)(((xy * x) + (yy * y)) / Whole);
            }
        }

        private sealed class Sized : Font
        {
            private const int MostKept = 2048;
            private readonly TrueTypeFont _font;
            private readonly int _pixels;
            private readonly Dictionary<int, Glyph> _glyphs = new Dictionary<int, Glyph>();
            private readonly Dictionary<int, int> _indexes = new Dictionary<int, int>();

            public Sized(TrueTypeFont font, int pixels)
            {
                _font = font;
                _pixels = pixels;
                Ascent = Math.Max(1, -Floor(-Scale(font.Signed(font._hhea, 4))));
                LineHeight = Ascent + Math.Max(0, -Floor(Scale(font.Signed(font._hhea, 6)))) + Math.Max(0, Round(Scale(font.Signed(font._hhea, 8))));
            }

            public override int Ascent { get; }

            public override int LineHeight { get; }

            public override Glyph Find(int character)
            {
                var index = IndexOf(character);
                if (_glyphs.TryGetValue(index, out var glyph))
                    return glyph;
                glyph = Draw(index);
                // Whoever shows every character there is does not keep them all.
                if (_glyphs.Count >= MostKept)
                    _glyphs.Clear();
                _glyphs[index] = glyph;
                return glyph;
            }

            public override int Kern(int left, int right) => left == 0 || _font._pairCount == 0 ? 0 : Round(Scale(_font.KernOf(IndexOf(left), IndexOf(right))));

            private int IndexOf(int character)
            {
                if (_indexes.TryGetValue(character, out var index))
                    return index;
                index = _font.GlyphOf(character);
                if (_indexes.Count >= MostKept)
                    _indexes.Clear();
                _indexes[character] = index;
                return index;
            }

            private Glyph Draw(int index)
            {
                var outline = new Outline(_font);
                var isWhole = outline.Add(index, 0);
                var advance = Math.Min(MaxSide, Round(Scale(_font.WidthOf(isWhole ? outline.WidthFrom : index))));
                var count = outline.X.Count;
                if (!isWhole || count == 0)
                    return Empty(advance);
                var left = int.MaxValue;
                var top = int.MaxValue;
                var right = int.MinValue;
                var bottom = int.MinValue;
                for (var i = 0; i < count; i++)
                {
                    var x = outline.X[i] = Scale(outline.X[i]);
                    var y = outline.Y[i] = Scale(-outline.Y[i]);
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                }

                left = Floor(left);
                top = Floor(top);
                var width = -Floor(-right) - left;
                var height = -Floor(-bottom) - top;
                if (width <= 0 || height <= 0 || width > MaxSide || height > MaxSide)
                    return Empty(advance);
                var raster = new OutlineRaster(width, height);
                var from = 0;
                foreach (var end in outline.Ends)
                {
                    Trace(raster, outline, from, end, left * OutlineRaster.One, top * OutlineRaster.One);
                    from = end;
                }

                return new Glyph(left, -top, width, height, advance, raster.Finish());
            }

            // Between two points that are not on the curve there is one that is, in the middle.
            private static void Trace(OutlineRaster raster, Outline outline, int from, int end, int left, int top)
            {
                var last = end - 1;
                int startX;
                int startY;
                if (outline.IsOnCurve[from])
                {
                    startX = outline.X[from] - left;
                    startY = outline.Y[from] - top;
                    from++;
                }
                else if (outline.IsOnCurve[last])
                {
                    startX = outline.X[last] - left;
                    startY = outline.Y[last] - top;
                    end--;
                }
                else
                {
                    startX = ((outline.X[from] + outline.X[last]) / 2) - left;
                    startY = ((outline.Y[from] + outline.Y[last]) / 2) - top;
                }

                var x = startX;
                var y = startY;
                var isTowards = false;
                var towardsX = 0;
                var towardsY = 0;
                for (var i = from; i < end; i++)
                {
                    var nextX = outline.X[i] - left;
                    var nextY = outline.Y[i] - top;
                    if (outline.IsOnCurve[i])
                    {
                        if (isTowards)
                            raster.Curve(x, y, towardsX, towardsY, nextX, nextY);
                        else
                            raster.Line(x, y, nextX, nextY);
                        x = nextX;
                        y = nextY;
                        isTowards = false;
                        continue;
                    }

                    if (isTowards)
                    {
                        var middleX = (towardsX + nextX) / 2;
                        var middleY = (towardsY + nextY) / 2;
                        raster.Curve(x, y, towardsX, towardsY, middleX, middleY);
                        x = middleX;
                        y = middleY;
                    }

                    towardsX = nextX;
                    towardsY = nextY;
                    isTowards = true;
                }

                if (isTowards)
                    raster.Curve(x, y, towardsX, towardsY, startX, startY);
                else
                    raster.Line(x, y, startX, startY);
            }

            private static Glyph Empty(int advance) => new Glyph(0, 0, 0, 0, advance, Glyph.Nothing);

            // From the font's units to 1/256 of a pixel, rounded.
            private int Scale(int units)
            {
                var twice = ((long)units * _pixels * OutlineRaster.One * 2) + _font.UnitsPerEm;
                var by = 2L * _font.UnitsPerEm;
                return (int)(twice >= 0 ? twice / by : -((-twice + by - 1) / by));
            }

            private static int Floor(int value) => value >> 8;

            private static int Round(int value) => (value + (OutlineRaster.One / 2)) >> 8;
        }
    }
}
