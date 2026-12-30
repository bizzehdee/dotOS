using System;
using System.Collections.Generic;
using DotKernel.Abi;

namespace DotKernel.Gui
{
    /// <summary>A PSF font file, version 1 or 2, as text consoles use: every character has the same size, and a pixel is covered or not. The file is not trusted.</summary>
    public sealed class BitmapFont : Font
    {
        private const int MaxSide = 128;
        private const int MaxGlyphs = 65_536;

        private readonly byte[] _file;
        private readonly int _bitmaps;              // where they begin
        private readonly int _count;
        private readonly int _bytes;                // of each
        private readonly int _width;
        private readonly int _height;
        private readonly Dictionary<int, int> _places = new Dictionary<int, int>();
        private readonly Dictionary<int, Glyph> _glyphs = new Dictionary<int, Glyph>();
        private bool _hasTable;

        private BitmapFont(byte[] file, int bitmaps, int count, int bytes, int width, int height)
        {
            _file = file;
            _bitmaps = bitmaps;
            _count = count;
            _bytes = bytes;
            _width = width;
            _height = height;
        }

        /// <summary>The file does not say where letters stand: a fifth of the height is below them.</summary>
        public override int Ascent => _height - (_height / 5);

        public override int LineHeight => _height;

        /// <summary><see cref="Status.InvalidArgument"/> for what is no such font.</summary>
        public static Status Read(byte[] file, out BitmapFont font)
        {
            font = null;
            if (file == null)
                return Status.InvalidArgument;
            var isOld = file.Length >= 4 && file[0] == 0x36 && file[1] == 0x04;
            if (!isOld && !(file.Length >= 32 && file[0] == 0x72 && file[1] == 0xB5 && file[2] == 0x4A && file[3] == 0x86))
                return Status.InvalidArgument;
            long bitmaps = isOld ? 4 : Word(file, 8);
            long count = isOld ? ((file[2] & 1) != 0 ? 512 : 256) : Word(file, 16);
            long bytes = isOld ? file[3] : Word(file, 20);
            long height = isOld ? file[3] : Word(file, 24);
            long width = isOld ? 8 : Word(file, 28);
            var hasTable = isOld ? (file[2] & 6) != 0 : (Word(file, 12) & 1) != 0;
            if (count == 0 || count > MaxGlyphs || width == 0 || width > MaxSide || height == 0 || height > MaxSide || bytes != height * ((width + 7) / 8)
                || bitmaps + (count * bytes) > file.Length)
                return Status.InvalidArgument;
            var made = new BitmapFont(file, (int)bitmaps, (int)count, (int)bytes, (int)width, (int)height);
            if (hasTable && isOld)
                made.ReadOldTable();
            else if (hasTable)
                made.ReadTable();
            made._hasTable = hasTable;
            font = made;
            return Status.Ok;
        }

        public override Glyph Find(int character)
        {
            if (!TryPlace(character, out var place) && !TryPlace('?', out place))
                place = 0;
            if (_glyphs.TryGetValue(place, out var glyph))
                return glyph;
            var coverage = new byte[_width * _height];
            for (var y = 0; y < _height; y++)
            {
                var row = _bitmaps + (place * _bytes) + (y * (_bytes / _height));
                for (var x = 0; x < _width; x++)
                    coverage[(y * _width) + x] = (byte)((_file[row + (x / 8)] & (0x80 >> (x % 8))) != 0 ? 0xFF : 0);
            }

            glyph = new Glyph(0, Ascent, _width, _height, _width, coverage);
            _glyphs[place] = glyph;
            return glyph;
        }

        // Without a table the characters are the places.
        private bool TryPlace(int character, out int place)
        {
            if (_hasTable)
                return _places.TryGetValue(character, out place);
            place = character;
            return character >= 0 && character < _count;
        }

        // Which characters each glyph is for. What is made of several is left out.
        private void ReadOldTable()
        {
            var isSequence = false;
            var place = 0;
            for (var at = _bitmaps + (_count * _bytes); at + 2 <= _file.Length && place < _count; at += 2)
            {
                var value = _file[at] | _file[at + 1] << 8;
                if (value == 0xFFFF)
                {
                    place++;
                    isSequence = false;
                }
                else if (value == 0xFFFE)
                {
                    isSequence = true;
                }
                else if (!isSequence)
                {
                    _places.TryAdd(value, place);
                }
            }
        }

        private void ReadTable()
        {
            var isSequence = false;
            var place = 0;
            for (var at = _bitmaps + (_count * _bytes); at < _file.Length && place < _count;)
            {
                var first = _file[at++];
                if (first == 0xFF)
                {
                    place++;
                    isSequence = false;
                    continue;
                }

                if (first == 0xFE)
                {
                    isSequence = true;
                    continue;
                }

                // UTF-8.
                var more = first < 0x80 ? 0 : first < 0xE0 ? 1 : first < 0xF0 ? 2 : 3;
                var value = more == 0 ? first : first & (0x3F >> more);
                for (; more > 0 && at < _file.Length && (_file[at] & 0xC0) == 0x80; more--)
                    value = value << 6 | (_file[at++] & 0x3F);
                if (more == 0 && !isSequence)
                    _places.TryAdd(value, place);
            }
        }

        private static uint Word(byte[] file, int at) => file[at] | (uint)file[at + 1] << 8 | (uint)file[at + 2] << 16 | (uint)file[at + 3] << 24;
    }
}
