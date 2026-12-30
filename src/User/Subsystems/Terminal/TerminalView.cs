#nullable enable
using System;
using DotOS.Gui;
using DotOS.Interfaces;

namespace DotOS.TerminalSubsystem
{
    /// <summary>
    /// Shows a <see cref="TerminalConsole"/> and types into it. The wheel and Shift with Page Up and Page Down move through what was written; the pointer selects; Control and
    /// Shift with C and V copy and paste.
    /// </summary>
    internal sealed class TerminalView : Widget
    {
        private const int WheelRows = 3;

        private readonly TerminalConsole _console;
        private readonly int _columns;
        private readonly int _rows;
        private readonly ScrollBar _bar;
        private TextPlace _anchor;                  // of what is selected, from here
        private TextPlace _end;                     // to here
        private bool _isHeld;

        /// <param name="columns">How many characters wide it would like to be.</param>
        /// <param name="rows">And how many lines high.</param>
        public TerminalView(TerminalConsole console, int columns, int rows)
        {
            _console = console;
            _columns = columns;
            _rows = rows;
            _bar = new ScrollBar(Invalidate);
            Adopt(_bar);
        }

        public override bool CanFocus => true;

        public override int ChildCount => 1;

        private Font Font => Theme.Code;

        private int Cell => Math.Max(1, Font.Measure("0"));

        private int Columns => Math.Max(1, (Bounds.Width - (2 * Theme.Space) - Theme.ScrollBar) / Cell);

        private int SeenRows => Math.Max(1, (Bounds.Height - Theme.Space) / Font.LineHeight);

        private TextPlace From => _anchor.IsBefore(_end) ? _anchor : _end;

        private TextPlace To => _anchor.IsBefore(_end) ? _end : _anchor;

        /// <summary>What it would like to be, with this theme.</summary>
        public static Size SizeOf(Theme theme, int columns, int rows) =>
            new Size((columns * theme.Code.Measure("0")) + (2 * theme.Space) + theme.ScrollBar, (rows * theme.Code.LineHeight) + theme.Space);

        public override Widget ChildAt(int index) => _bar;

        public override Size Measure(int width)
        {
            var size = SizeOf(Theme, _columns, _rows);
            return new Size(Math.Min(width, size.Width), size.Height);
        }

        /// <summary>There is something new. Who looks at the end goes on seeing the end.</summary>
        public void ShowNew()
        {
            var wasAtEnd = _bar.Position + _bar.Seen >= _bar.Total;
            UpdateBar();
            if (wasAtEnd)
                _bar.MoveTo(_bar.Total);
            Invalidate();
        }

        public override void Paint(Canvas canvas)
        {
            canvas.Fill(new Rect(0, 0, Bounds.Width, Bounds.Height), Theme.Field);
            var columns = Columns;
            _console.Enter();
            var text = _console.Text;
            var row = -_bar.Position;
            for (var i = text.First; i <= text.Last && row < SeenRows; i++)
            {
                var line = text.Line(i);
                var rows = RowsOf(text, i, columns);
                for (var j = Math.Max(0, -row); j < rows && row + j < SeenRows; j++)
                    PaintRow(canvas, line, i, j * columns, columns, Top(row + j));
                if (i == text.Last && row + (text.Column / columns) is var at && at >= 0 && at < SeenRows)
                    PaintCaret(canvas, line, text.Column, Theme.Space + (text.Column % columns * Cell), Top(at));
                row += rows;
            }

            _console.Leave();
        }

        public override bool KeyDown(KeyPress key)
        {
            var isShift = key.Has(Modifiers.Shift);
            switch (key.Code)
            {
                case KeyCode.PageUp when isShift:
                    _bar.MoveTo(_bar.Position - Math.Max(1, SeenRows - 1));
                    return true;
                case KeyCode.PageDown when isShift:
                    _bar.MoveTo(_bar.Position + Math.Max(1, SeenRows - 1));
                    return true;
                case KeyCode.C when isShift && key.Has(Modifiers.Control):
                    Copy();
                    return true;
                case KeyCode.V when isShift && key.Has(Modifiers.Control):
                    Paste();
                    return true;
                case KeyCode.Enter:
                    Type('\n');
                    return true;
                case KeyCode.Backspace:
                    Type('\b');
                    return true;
            }

            // Control and Alt are for shortcuts; AltGr types.
            if (key.Character < ' ' || key.Character == 0x7F || key.Has(Modifiers.Control) || key.Has(Modifiers.Alt))
                return false;
            Type(key.Character);
            return true;
        }

        public override bool PointerDown(int x, int y, Modifiers modifiers)
        {
            _isHeld = true;
            _end = PlaceAt(x, y);
            if ((modifiers & Modifiers.Shift) == 0)
                _anchor = _end;
            Invalidate();
            return true;
        }

        public override void PointerMove(int x, int y)
        {
            if (!_isHeld)
                return;
            // Beyond an edge it goes on by a row.
            if (y < 0 || y >= Bounds.Height)
                _bar.MoveTo(_bar.Position + (y < 0 ? -1 : 1));
            _end = PlaceAt(x, y);
            Invalidate();
        }

        public override void PointerUp(int x, int y) => _isHeld = false;

        public override bool Wheel(int steps) => _bar.MoveTo(_bar.Position + (steps * WheelRows));

        protected override void Arrange()
        {
            var wasAtEnd = _bar.Position + _bar.Seen >= _bar.Total;
            UpdateBar();
            if (wasAtEnd)
                _bar.MoveTo(_bar.Total);
            _bar.Place(new Rect(Bounds.Width - Theme.ScrollBar, 0, Theme.ScrollBar, Bounds.Height));
        }

        // At least one, and one for the caret behind a line that just fits.
        private static int RowsOf(TerminalText text, int number, int columns)
        {
            var length = text.Line(number).Length;
            return number == text.Last ? (Math.Max(length - 1, text.Column) / columns) + 1 : (Math.Max(0, length - 1) / columns) + 1;
        }

        private int Top(int row) => (Theme.Space / 2) + (row * Font.LineHeight);

        // Total, Seen and Position are rows.
        private void UpdateBar()
        {
            var columns = Columns;
            var rows = 0;
            _console.Enter();
            for (var i = _console.Text.First; i <= _console.Text.Last; i++)
                rows += RowsOf(_console.Text, i, columns);
            _console.Leave();
            _bar.Set(rows, SeenRows);
        }

        private void PaintRow(Canvas canvas, ReadOnlySpan<char> line, int number, int start, int columns, int top)
        {
            var end = Math.Min(line.Length, start + columns);
            // The end of a line that is selected too is as wide as a character.
            var from = number < From.Line ? int.MaxValue : number == From.Line ? From.Column : 0;
            var to = number > To.Line ? 0 : number == To.Line ? To.Column : line.Length + 1;
            from = Math.Max(from, start);
            to = Math.Min(to, start + columns);
            if (from < to)
                canvas.Fill(new Rect(Theme.Space + ((from - start) * Cell), top, (to - from) * Cell, Font.LineHeight), Theme.Accent);
            // Each in its cell: a character that the font has from elsewhere can have another width.
            for (var i = start; i < end; i++)
            {
                if (line[i] != ' ')
                    canvas.Text(Font, line.Slice(i, 1), Theme.Space + ((i - start) * Cell), top, i >= from && i < to ? Theme.OnAccent : Theme.Foreground);
            }
        }

        private void PaintCaret(Canvas canvas, ReadOnlySpan<char> line, int column, int left, int top)
        {
            var area = new Rect(left, top, Cell, Font.LineHeight);
            if (!HasFocus)
            {
                canvas.Frame(area, Theme.Faint);
                return;
            }

            canvas.Fill(area, Theme.Foreground);
            if (column < line.Length && line[column] != ' ')
                canvas.Text(Font, line.Slice(column, 1), left, top, Theme.Field);
        }

        private TextPlace PlaceAt(int x, int y)
        {
            var columns = Columns;
            var wanted = _bar.Position + Math.Max(0, Math.Min(SeenRows - 1, (y - (Theme.Space / 2)) / Font.LineHeight));
            // Between two characters, whichever is nearer.
            var column = Math.Max(0, Math.Min(columns, (x - Theme.Space + (Cell / 2)) / Cell));
            _console.Enter();
            var text = _console.Text;
            var number = text.First;
            while (number < text.Last && wanted >= RowsOf(text, number, columns))
                wanted -= RowsOf(text, number++, columns);
            var place = new TextPlace(number, Math.Min(text.Line(number).Length, (wanted * columns) + column));
            _console.Leave();
            return place;
        }

        private void Copy()
        {
            if (_anchor.Is(_end))
                return;
            _console.Enter();
            Surface.Clipboard = _console.Text.Between(From, To);
            _console.Leave();
        }

        // A newline becomes a space: what was copied from somebody's output must not run before the person has seen it and pressed Enter.
        private void Paste()
        {
            foreach (var each in Surface.Clipboard.AsSpan())
                Type(each == '\n' ? ' ' : each);
        }

        private void Type(char character)
        {
            _anchor = _end;
            _bar.MoveTo(_bar.Total);
            _console.Type(character);
        }
    }
}
