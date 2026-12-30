using System;
using DotOS.Interfaces;

namespace DotOS.Gui
{
    /// <summary>One line of text to type into. Shift with a key that moves selects, Control moves by words, and Control with A, C, X and V
    /// selects all, copies, cuts and pastes.</summary>
    public sealed class TextBox : Widget
    {
        private const int CaretRoom = 2;
        private readonly int _columns;
        private string _text = string.Empty;
        private int _caret;
        private int _anchor;                        // the other end of what is selected
        private bool _isHeld;
        private int _scroll;                        // pixels of the text left of what is seen

        /// <param name="columns">How many digits wide it would like to be.</param>
        public TextBox(int columns = 20) => _columns = columns;

        /// <summary>The text was changed by the person, not by the app.</summary>
        public Action Edited { get; set; }

        /// <summary>Enter was pressed.</summary>
        public Action Submitted { get; set; }

        public int MaxLength { get; set; } = 1024;

        public string Text
        {
            get => _text;
            set
            {
                _text = value ?? string.Empty;
                _caret = _anchor = _text.Length;
                Invalidate();
            }
        }

        public int Caret => _caret;

        public string Selected => _text.Substring(Math.Min(_caret, _anchor), Math.Max(_caret, _anchor) - Math.Min(_caret, _anchor));

        public override bool CanFocus => true;

        private int Inner => Math.Max(1, Bounds.Width - (2 * Theme.Space));

        /// <param name="from">Selects from here.</param>
        /// <param name="to">To here, where the caret is then.</param>
        public void Select(int from, int to)
        {
            _anchor = Math.Min(_text.Length, Math.Max(0, from));
            _caret = Math.Min(_text.Length, Math.Max(0, to));
            Invalidate();
        }

        public override Size Measure(int width) => new Size(Math.Min(width, (_columns * Theme.Text.Measure("0")) + (2 * Theme.Space)), Theme.Text.LineHeight + Theme.Space);

        public override void Paint(Canvas canvas)
        {
            var all = new Rect(0, 0, Bounds.Width, Bounds.Height);
            canvas.FillRound(all, Theme.Radius, Theme.Field, HasFocus ? Theme.Accent : Theme.Edge);
            var font = Theme.Text;
            var caret = font.Measure(Before(_caret));
            // The caret is always in sight, and nothing is hidden on the left that there is room for.
            _scroll = Math.Min(_scroll, caret);
            _scroll = Math.Max(_scroll, caret + CaretRoom - Inner);
            _scroll = Math.Max(0, Math.Min(_scroll, font.Measure(_text) + CaretRoom - Inner));
            var clip = canvas.Narrow(all.Inset(Theme.Space, 2));
            var left = Theme.Space - _scroll;
            var top = (Bounds.Height - font.LineHeight) / 2;
            canvas.Text(font, _text, left, top, IsEnabled ? Theme.Foreground : Theme.Faint);
            if (HasFocus && _caret != _anchor)
            {
                var other = font.Measure(Before(_anchor));
                var from = left + Math.Min(caret, other);
                var selected = canvas.Narrow(new Rect(from, top, Math.Max(caret, other) - Math.Min(caret, other), font.LineHeight));
                canvas.Fill(canvas.Clip, Theme.Accent);
                canvas.Text(font, _text, left, top, Theme.OnAccent);
                canvas.Restore(selected);
            }

            if (HasFocus)
                canvas.Fill(new Rect(left + caret, top, 1, font.LineHeight), Theme.Foreground);
            canvas.Restore(clip);
        }

        public override bool KeyDown(KeyPress key)
        {
            var isSelecting = key.Has(Modifiers.Shift);
            var isByWord = key.Has(Modifiers.Control);
            switch (key.Code)
            {
                case KeyCode.Left:
                    MoveTo(_caret != _anchor && !isSelecting ? Math.Min(_caret, _anchor) : isByWord ? WordBefore() : Step(-1), isSelecting);
                    return true;
                case KeyCode.Right:
                    MoveTo(_caret != _anchor && !isSelecting ? Math.Max(_caret, _anchor) : isByWord ? WordAfter() : Step(1), isSelecting);
                    return true;
                case KeyCode.Home:
                    MoveTo(0, isSelecting);
                    return true;
                case KeyCode.End:
                    MoveTo(_text.Length, isSelecting);
                    return true;
                case KeyCode.Backspace:
                    if (_caret == _anchor)
                        _anchor = isByWord ? WordBefore() : Step(-1);
                    Replace(string.Empty);
                    return true;
                case KeyCode.Delete:
                    if (_caret == _anchor)
                        _anchor = isByWord ? WordAfter() : Step(1);
                    Replace(string.Empty);
                    return true;
                case KeyCode.Enter when Submitted != null:
                    Submitted();
                    return true;
                case KeyCode.A when isByWord && !key.Has(Modifiers.Alt):
                    Select(0, _text.Length);
                    return true;
                case KeyCode.C when isByWord && !key.Has(Modifiers.Alt):
                    Copy();
                    return true;
                case KeyCode.X when isByWord && !key.Has(Modifiers.Alt):
                    Copy();
                    if (_caret != _anchor)
                        Replace(string.Empty);
                    return true;
                case KeyCode.V when isByWord && !key.Has(Modifiers.Alt):
                    // It has one line.
                    Replace(Surface.Clipboard.Replace('\n', ' '));
                    return true;
            }

            // Control and Alt are for shortcuts; AltGr types.
            if (key.Character < ' ' || key.Character == 0x7F || key.Has(Modifiers.Control) || key.Has(Modifiers.Alt))
                return false;
            Replace(new string(key.Character, 1));
            return true;
        }

        public override bool PointerDown(int x, int y, Modifiers modifiers)
        {
            _isHeld = true;
            MoveTo(IndexAt(x), (modifiers & Modifiers.Shift) != 0);
            return true;
        }

        public override void PointerUp(int x, int y) => _isHeld = false;

        public override void PointerMove(int x, int y)
        {
            if (_isHeld)
                MoveTo(IndexAt(x), true);
        }

        private void Copy()
        {
            if (_caret != _anchor)
                Surface.Clipboard = Selected;
        }

        private ReadOnlySpan<char> Before(int index) => _text.AsSpan().Slice(0, index);

        private int IndexAt(int x) => Theme.Text.IndexAt(_text, x - Theme.Space + _scroll);

        private void MoveTo(int index, bool isSelecting)
        {
            _caret = index;
            if (!isSelecting)
                _anchor = index;
            Invalidate();
        }

        private void Replace(string with)
        {
            var from = Math.Min(_caret, _anchor);
            var to = Math.Max(_caret, _anchor);
            if ((from == to && with.Length == 0) || _text.Length - (to - from) + with.Length > MaxLength)
                return;
            _text = _text.Substring(0, from) + with + _text.Substring(to);
            _caret = _anchor = from + with.Length;
            Invalidate();
            Edited?.Invoke();
        }

        // Never between the two halves of one character.
        private int Step(int by)
        {
            var at = _caret + by;
            if (at < 0 || at > _text.Length)
                return _caret;
            return at > 0 && at < _text.Length && _text[at] >= 0xDC00 && _text[at] <= 0xDFFF && _text[at - 1] >= 0xD800 && _text[at - 1] <= 0xDBFF ? at + by : at;
        }

        private int WordBefore()
        {
            var at = _caret;
            while (at > 0 && _text[at - 1] == ' ')
                at--;
            while (at > 0 && _text[at - 1] != ' ')
                at--;
            return at;
        }

        private int WordAfter()
        {
            var at = _caret;
            while (at < _text.Length && _text[at] != ' ')
                at++;
            while (at < _text.Length && _text[at] == ' ')
                at++;
            return at;
        }
    }
}
