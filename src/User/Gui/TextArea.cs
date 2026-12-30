using System;
using DotOS.Interfaces;

namespace DotOS.Gui
{
    /// <summary>
    /// Text with lines to type into, in the font whose characters all have the same width. Shift with a key that moves selects, Control moves by words, and Control with
    /// A, C, X, V, Z and Y selects all, copies, cuts, pastes, undoes and does again. Long lines are not broken.
    /// </summary>
    public sealed class TextArea : Widget
    {
        private const int CaretRoom = 2;
        private const int TabColumns = 4;
        private const int WheelLines = 3;

        private readonly TextBuffer _text = new TextBuffer();
        private readonly ScrollBar _bar;
        private readonly int _columns;
        private readonly int _rows;
        private TextPlace _caret;
        private TextPlace _anchor;                  // the other end of what is selected
        private int _wantedX = -1;                  // where Up and Down want to be; -1 for where the caret is
        private int _scroll;                        // pixels of the lines left of what is seen
        private bool _isHeld;

        /// <param name="columns">How many characters wide it would like to be.</param>
        /// <param name="rows">And how many lines high.</param>
        public TextArea(int columns = 80, int rows = 25)
        {
            _columns = columns;
            _rows = rows;
            _bar = new ScrollBar(Invalidate);
            Adopt(_bar);
        }

        /// <summary>The text was changed by the person, not by the app.</summary>
        public Action Edited { get; set; }

        /// <summary>Characters. What would make it longer is not taken.</summary>
        public int MaxLength { get; set; } = 1 << 20;

        /// <summary>Lines are separated by <c>\n</c>. Given another, nothing can be undone, and the caret is at its beginning.</summary>
        public string Text
        {
            get => _text.Text();
            set
            {
                _text.Set(value ?? string.Empty);
                _caret = _anchor = default;
                _scroll = 0;
                Follow();
            }
        }

        public int LineCount => _text.LineCount;

        public TextPlace Caret => _caret;

        public string Selected => _text.Text(First, Last);

        public bool HasSelection => !_caret.Is(_anchor);

        public bool CanUndo => _text.CanUndo;

        public bool CanRedo => _text.CanRedo;

        public override bool CanFocus => true;

        public override int ChildCount => 1;

        private TextPlace First => _caret.IsBefore(_anchor) ? _caret : _anchor;

        private TextPlace Last => _caret.IsBefore(_anchor) ? _anchor : _caret;

        private Font Font => Theme.Code;

        private Rect Inner => new Rect(Theme.Space, 2, Math.Max(1, Bounds.Width - (2 * Theme.Space) - Theme.ScrollBar), Math.Max(1, Bounds.Height - 4));

        public override Widget ChildAt(int index) => _bar;

        /// <param name="from">Selects from here.</param>
        /// <param name="to">To here, where the caret is then.</param>
        public void Select(TextPlace from, TextPlace to)
        {
            _anchor = Within(from);
            MoveTo(Within(to), isSelecting: true);
        }

        public void SelectAll() => Select(default, _text.End);

        public void Copy()
        {
            if (HasSelection)
                Surface.Clipboard = Selected;
        }

        public void Cut()
        {
            if (!HasSelection)
                return;
            Copy();
            Replace(string.Empty);
        }

        public void Paste() => Replace(Surface.Clipboard);

        public void Undo()
        {
            if (_text.Undo(out var from, out var to))
                ShowEdit(from, to);
        }

        public void Redo()
        {
            if (_text.Redo(out var from, out var to))
                ShowEdit(from, to);
        }

        public override Size Measure(int width) => new Size(Math.Min(width, (_columns * Font.Measure("0")) + (2 * Theme.Space) + Theme.ScrollBar), (_rows * Font.LineHeight) + 4);

        public override void Paint(Canvas canvas)
        {
            var all = new Rect(0, 0, Bounds.Width, Bounds.Height);
            canvas.Fill(all, Theme.Field);
            canvas.Frame(all, HasFocus ? Theme.Accent : Theme.Edge);
            var inner = Inner;
            var clip = canvas.Narrow(inner);
            var height = Font.LineHeight;
            for (var i = _bar.Position / height; i < _text.LineCount && (i * height) - _bar.Position < inner.Height; i++)
                PaintLine(canvas, i, inner.Left - _scroll, inner.Top + (i * height) - _bar.Position);
            canvas.Restore(clip);
        }

        public override bool KeyDown(KeyPress key)
        {
            var isSelecting = key.Has(Modifiers.Shift);
            var isControl = key.Has(Modifiers.Control);
            switch (key.Code)
            {
                case KeyCode.Left:
                    MoveTo(HasSelection && !isSelecting ? First : isControl ? WordBefore() : Before(_caret), isSelecting);
                    return true;
                case KeyCode.Right:
                    MoveTo(HasSelection && !isSelecting ? Last : isControl ? WordAfter() : After(_caret), isSelecting);
                    return true;
                case KeyCode.Up:
                    MoveLines(-1, isSelecting);
                    return true;
                case KeyCode.Down:
                    MoveLines(1, isSelecting);
                    return true;
                case KeyCode.PageUp:
                    MoveLines(-Page(), isSelecting);
                    return true;
                case KeyCode.PageDown:
                    MoveLines(Page(), isSelecting);
                    return true;
                case KeyCode.Home:
                    MoveTo(isControl ? default : new TextPlace(_caret.Line, 0), isSelecting);
                    return true;
                case KeyCode.End:
                    MoveTo(isControl ? _text.End : new TextPlace(_caret.Line, _text.Line(_caret.Line).Length), isSelecting);
                    return true;
                case KeyCode.Backspace:
                    if (!HasSelection)
                        _anchor = isControl ? WordBefore() : Before(_caret);
                    Replace(string.Empty);
                    return true;
                case KeyCode.Delete:
                    if (!HasSelection)
                        _anchor = isControl ? WordAfter() : After(_caret);
                    Replace(string.Empty);
                    return true;
                case KeyCode.Enter when !isControl && !key.Has(Modifiers.Alt):
                    Replace("\n");
                    return true;
                // Back out of it with Shift.
                case KeyCode.Tab when key.Modifiers == Modifiers.None:
                    Replace("\t");
                    return true;
            }

            if (isControl && !key.Has(Modifiers.Alt))
                return Command(key.Code);
            // Control and Alt are for shortcuts; AltGr types.
            if (key.Character < ' ' || key.Character == 0x7F || isControl || key.Has(Modifiers.Alt))
                return false;
            Replace(new string(key.Character, 1));
            return true;
        }

        public override bool PointerDown(int x, int y, Modifiers modifiers)
        {
            _isHeld = true;
            MoveTo(PlaceAt(x, y), (modifiers & Modifiers.Shift) != 0);
            return true;
        }

        public override void PointerUp(int x, int y) => _isHeld = false;

        // Beyond an edge it scrolls, as the caret is always in sight.
        public override void PointerMove(int x, int y)
        {
            if (_isHeld)
                MoveTo(PlaceAt(x, y), isSelecting: true);
        }

        public override bool Wheel(int steps) => _bar.MoveTo(_bar.Position + (steps * WheelLines * Font.LineHeight));

        protected override void Arrange()
        {
            _bar.Set(_text.LineCount * Font.LineHeight, Inner.Height);
            _bar.Place(new Rect(Bounds.Width - 1 - Theme.ScrollBar, 1, Theme.ScrollBar, Math.Max(0, Bounds.Height - 2)));
        }

        private bool Command(KeyCode code)
        {
            switch (code)
            {
                case KeyCode.A:
                    SelectAll();
                    return true;
                case KeyCode.C:
                    Copy();
                    return true;
                case KeyCode.X:
                    Cut();
                    return true;
                case KeyCode.V:
                    Paste();
                    return true;
                case KeyCode.Z:
                    Undo();
                    return true;
                case KeyCode.Y:
                    Redo();
                    return true;
                default:
                    return false;
            }
        }

        private void PaintLine(Canvas canvas, int index, int left, int top)
        {
            var line = _text.Line(index);
            PaintText(canvas, line, left, top, IsEnabled ? Theme.Foreground : Theme.Faint);
            if (!HasFocus)
                return;
            if (HasSelection && index >= First.Line && index <= Last.Line)
            {
                var from = index == First.Line ? XOf(line, First.Column) : 0;
                // The end of a line that is selected too is as wide as a character.
                var to = index == Last.Line ? XOf(line, Last.Column) : XOf(line, line.Length) + Font.Measure(" ");
                var selected = canvas.Narrow(new Rect(left + from, top, to - from, Font.LineHeight));
                canvas.Fill(canvas.Clip, Theme.Accent);
                PaintText(canvas, line, left, top, Theme.OnAccent);
                canvas.Restore(selected);
            }

            if (index == _caret.Line)
                canvas.Fill(new Rect(left + XOf(line, _caret.Column), top, 1, Font.LineHeight), Theme.Foreground);
        }

        private void PaintText(Canvas canvas, string line, int left, int top, uint colour)
        {
            var x = 0;
            for (var at = 0; at < line.Length;)
            {
                var part = UntilTab(line, at, line.Length);
                if (part.Length != 0)
                    canvas.Text(Font, part, left + x, top, colour);
                x = Pass(line, part, ref at, x);
            }
        }

        private int XOf(string line, int column)
        {
            var x = 0;
            for (var at = 0; at < column;)
                x = Pass(line, UntilTab(line, at, column), ref at, x);
            return x;
        }

        private int ColumnAt(string line, int wanted)
        {
            var x = 0;
            for (var at = 0; at < line.Length;)
            {
                var part = UntilTab(line, at, line.Length);
                var width = Font.Measure(part);
                if (wanted < x + width)
                    return at + Font.IndexAt(part, wanted - x);
                if (part.Length == 0 && wanted < (x + NextTab(x) + 1) / 2)
                    return at;
                x = Pass(line, part, ref at, x);
            }

            return line.Length;
        }

        private static ReadOnlySpan<char> UntilTab(string line, int from, int to)
        {
            var end = from;
            while (end < to && line[end] != '\t')
                end++;
            return line.AsSpan().Slice(from, end - from);
        }

        // Over what stands before a tab, or over the tab itself.
        private int Pass(string line, ReadOnlySpan<char> part, ref int at, int x)
        {
            at += Math.Max(1, part.Length);
            return part.Length != 0 ? x + Font.Measure(part) : NextTab(x);
        }

        private int NextTab(int x)
        {
            var width = TabColumns * Font.Measure(" ");
            return width == 0 ? x : ((x / width) + 1) * width;
        }

        private TextPlace PlaceAt(int x, int y)
        {
            var inner = Inner;
            // Not a whole line further for a pointer far away, or it would run.
            y = Math.Max(-1, Math.Min(inner.Height, y - inner.Top)) + _bar.Position;
            var line = y < 0 ? 0 : Math.Min(_text.LineCount - 1, y / Font.LineHeight);
            return new TextPlace(line, ColumnAt(_text.Line(line), x - inner.Left + _scroll));
        }

        private TextPlace Within(TextPlace place)
        {
            var line = Math.Min(_text.LineCount - 1, Math.Max(0, place.Line));
            return new TextPlace(line, Math.Min(_text.Line(line).Length, Math.Max(0, place.Column)));
        }

        private int Page() => Math.Max(1, (Inner.Height / Font.LineHeight) - 1);

        private void MoveLines(int by, bool isSelecting)
        {
            var x = _wantedX >= 0 ? _wantedX : XOf(_text.Line(_caret.Line), _caret.Column);
            var line = Math.Min(_text.LineCount - 1, Math.Max(0, _caret.Line + by));
            MoveTo(new TextPlace(line, ColumnAt(_text.Line(line), x)), isSelecting);
            _wantedX = x;
        }

        private void MoveTo(TextPlace place, bool isSelecting)
        {
            _text.Break();
            _caret = place;
            if (!isSelecting)
                _anchor = place;
            Follow();
        }

        private void Replace(string with)
        {
            var from = First;
            var to = Last;
            if ((from.Is(to) && with.Length == 0) || _text.Length - Selected.Length + with.Length > MaxLength)
            {
                _anchor = _caret;
                return;
            }

            _caret = _anchor = _text.Replace(from, to, with);
            Follow();
            Edited?.Invoke();
        }

        private void ShowEdit(TextPlace from, TextPlace to)
        {
            _anchor = from;
            _caret = to;
            Follow();
            Edited?.Invoke();
        }

        // The caret comes in sight.
        private void Follow()
        {
            _wantedX = -1;
            if (Surface == null)
                return;
            var inner = Inner;
            _bar.Set(_text.LineCount * Font.LineHeight, inner.Height);
            _bar.Show(_caret.Line * Font.LineHeight, (_caret.Line + 1) * Font.LineHeight);
            var x = XOf(_text.Line(_caret.Line), _caret.Column);
            _scroll = Math.Max(0, Math.Max(Math.Min(_scroll, x), x + CaretRoom - inner.Width));
            Invalidate();
        }

        // Never between the two halves of one character.
        private TextPlace Before(TextPlace place)
        {
            if (place.Column == 0)
                return place.Line == 0 ? place : new TextPlace(place.Line - 1, _text.Line(place.Line - 1).Length);
            var line = _text.Line(place.Line);
            var isPair = place.Column > 1 && IsSecondHalf(line[place.Column - 1]) && IsFirstHalf(line[place.Column - 2]);
            return new TextPlace(place.Line, place.Column - (isPair ? 2 : 1));
        }

        private TextPlace After(TextPlace place)
        {
            var line = _text.Line(place.Line);
            if (place.Column == line.Length)
                return place.Line == _text.LineCount - 1 ? place : new TextPlace(place.Line + 1, 0);
            var isPair = place.Column + 1 < line.Length && IsFirstHalf(line[place.Column]) && IsSecondHalf(line[place.Column + 1]);
            return new TextPlace(place.Line, place.Column + (isPair ? 2 : 1));
        }

        private static bool IsFirstHalf(char character) => character >= 0xD800 && character <= 0xDBFF;

        private static bool IsSecondHalf(char character) => character >= 0xDC00 && character <= 0xDFFF;

        private static bool IsSpace(char character) => character == ' ' || character == '\t';

        private TextPlace WordBefore()
        {
            if (_caret.Column == 0)
                return Before(_caret);
            var line = _text.Line(_caret.Line);
            var at = _caret.Column;
            while (at > 0 && IsSpace(line[at - 1]))
                at--;
            while (at > 0 && !IsSpace(line[at - 1]))
                at--;
            return new TextPlace(_caret.Line, at);
        }

        private TextPlace WordAfter()
        {
            var line = _text.Line(_caret.Line);
            if (_caret.Column == line.Length)
                return After(_caret);
            var at = _caret.Column;
            while (at < line.Length && !IsSpace(line[at]))
                at++;
            while (at < line.Length && IsSpace(line[at]))
                at++;
            return new TextPlace(_caret.Line, at);
        }
    }
}
