using System;

namespace DotKernel.DisplaySubsystem
{
    /// <summary>
    /// The console's text as a surface (#94): cells of one character each, in the order in which they were written, scrolling when the last row is full. It understands
    /// what Console writes and no more: newline, tab, backspace, and the sequences for the trusted prompt's label. For one thread at a time. Pure: tested on the host.
    /// </summary>
    internal sealed class TextScreen : IPixels
    {
        private const uint Paper = 0xFF101418;
        private const uint Ink = 0xFFD8DCE0;
        private const int TabCells = 8;
        private const ushort Inverse = 0x8000;
        private const int CursorTop = Font.Height - 3;

        private readonly ushort[] _cells;                   // a character, and whether it is inverse
        private readonly bool[] _continues;                 // whether the line goes on in the row below
        private int _top;                                   // which row of the arrays is the first on the screen
        private int _x;
        private int _y;
        private ushort _style;
        private int _sequence;                              // how much of an escape sequence has come
        private char _parameter;
        private Area _changed;

        public TextScreen(int width, int height)
        {
            Width = width;
            Height = height;
            Columns = Math.Max(1, width / Font.Width);
            Rows = Math.Max(1, height / Font.Height);
            _cells = new ushort[Columns * Rows];
            _continues = new bool[Rows];
            for (var i = 0; i < _cells.Length; i++)
                _cells[i] = ' ';
        }

        public int Width { get; }

        public int Height { get; }

        public int Columns { get; }

        public int Rows { get; }

        /// <summary>The pixels that have changed since this was asked last.</summary>
        public Area TakeChanged()
        {
            var changed = new Area(_changed.Left * Font.Width, _changed.Top * Font.Height, _changed.Right * Font.Width, _changed.Bottom * Font.Height);
            _changed = default;
            return changed;
        }

        public void Write(string text)
        {
            Touch(_x, _y);                                  // the cursor goes from there
            foreach (var each in text.AsSpan())
                Write(each);
            Touch(_x, _y);
        }

        /// <summary>What a row shows, for tests.</summary>
        public string Line(int row)
        {
            var letters = new char[Columns];
            for (var i = 0; i < Columns; i++)
                letters[i] = (char)(_cells[Index(i, row)] & ~Inverse);
            return new string(letters);
        }

        public bool IsInverse(int column, int row) => (_cells[Index(column, row)] & Inverse) != 0;

        public void CopyRow(int x, int y, Span<uint> into)
        {
            var row = y / Font.Height;
            var line = y % Font.Height;
            for (var i = 0; i < into.Length;)
            {
                var column = (x + i) / Font.Width;
                var bit = (x + i) % Font.Width;
                // What is left over at the edges stays empty.
                if (column >= Columns || row >= Rows)
                {
                    into[i++] = Paper;
                    continue;
                }

                var cell = _cells[Index(column, row)];
                uint bits = Font.Rows[Font.Offset((char)(cell & ~Inverse)) + line];
                if (column == _x && row == _y && line >= CursorTop)
                    bits = 0xFF;
                var isInverse = (cell & Inverse) != 0;
                var ink = isInverse ? Paper : Ink;
                var paper = isInverse ? Ink : Paper;
                for (; bit < Font.Width && i < into.Length; bit++, i++)
                    into[i] = (bits & (0x80u >> bit)) != 0 ? ink : paper;
            }
        }

        private void Write(char character)
        {
            if (_sequence != 0)
            {
                Sequence(character);
                return;
            }

            switch (character)
            {
                case '\u001b':
                    _sequence = 1;
                    break;
                case '\n':
                    NewLine(false);
                    break;
                case '\t':
                    do
                        Put(' ');
                    while (_x % TabCells != 0 && _x < Columns);
                    break;
                case '\b':
                    // Onto the line above when that went on here: what was typed can be longer than a row.
                    if (_x != 0)
                        _x--;
                    else if (_y != 0 && _continues[(_top + _y - 1) % Rows])
                    {
                        _x = Columns - 1;
                        _y--;
                    }

                    Touch(_x, _y);
                    break;
                case >= ' ':
                    Put(character < '\u007f' ? character : '?');
                    break;
            }
        }

        // ESC [ one digit m: 7 is inverse and 0 is not. Of any other nothing is shown.
        private void Sequence(char character)
        {
            if (_sequence == 1 && character == '[')
            {
                _sequence = 2;
                _parameter = '0';
            }
            else if (_sequence == 2 && character is >= '0' and <= '9')
            {
                _parameter = character;
            }
            else
            {
                if (_sequence == 2 && character == 'm')
                    _style = _parameter == '7' ? Inverse : (ushort)0;
                _sequence = 0;
            }
        }

        private void Put(char character)
        {
            // Only now, so that a line that just fits is not followed by an empty one.
            if (_x == Columns)
                NewLine(true);
            _cells[Index(_x, _y)] = (ushort)(character | _style);
            Touch(_x, _y);
            _x++;
        }

        private void NewLine(bool isContinued)
        {
            _continues[(_top + _y) % Rows] = isContinued;
            _x = 0;
            if (_y + 1 < Rows)
            {
                _y++;
                return;
            }

            _top = (_top + 1) % Rows;
            _continues[(_top + _y) % Rows] = false;
            for (var i = 0; i < Columns; i++)
                _cells[Index(i, _y)] = ' ';
            _changed = new Area(0, 0, Columns, Rows);
        }

        private int Index(int column, int row) => (_top + row) % Rows * Columns + column;

        private void Touch(int column, int row)
        {
            if (column < Columns)
                _changed = _changed.Union(new Area(column, row, column + 1, row + 1));
        }
    }
}
