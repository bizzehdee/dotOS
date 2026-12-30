using System;
using System.Collections.Generic;
using System.Text;

namespace DotOS.Gui
{
    /// <summary>Between two characters of a text with lines, both counted from 0.</summary>
    public readonly struct TextPlace
    {
        public TextPlace(int line, int column)
        {
            Line = line;
            Column = column;
        }

        public int Line { get; }

        public int Column { get; }

        public bool Is(TextPlace other) => Line == other.Line && Column == other.Column;

        public bool IsBefore(TextPlace other) => Line < other.Line || (Line == other.Line && Column < other.Column);
    }

    /// <summary>The text of a <see cref="TextArea"/>: its lines, without their ends, and what was done to them.</summary>
    internal sealed class TextBuffer
    {
        private const int MostEdits = 1000;
        private const int MostUndoCharacters = 1 << 21;     // twice the largest text that the editor opens

        private readonly List<string> _lines = new List<string> { string.Empty };
        private readonly List<Edit> _done = new List<Edit>();
        private readonly List<Edit> _undone = new List<Edit>();
        private int _remembered;                            // characters in _done
        private bool _isTypingOn;                           // the last edit takes what is typed next

        public int LineCount => _lines.Count;

        /// <summary>Characters, with one for the end of each line but the last.</summary>
        public int Length { get; private set; }

        public TextPlace End => new TextPlace(_lines.Count - 1, _lines[_lines.Count - 1].Length);

        public bool CanUndo => _done.Count != 0;

        public bool CanRedo => _undone.Count != 0;

        public string Line(int index) => _lines[index];

        /// <summary>Another text, and nothing to undo.</summary>
        public void Set(string text)
        {
            _lines.Clear();
            _lines.AddRange(text.Split('\n'));
            Length = text.Length;
            _done.Clear();
            _undone.Clear();
            _remembered = 0;
            _isTypingOn = false;
        }

        public string Text() => Text(default, End);

        public string Text(TextPlace from, TextPlace to)
        {
            if (from.Line == to.Line)
                return _lines[from.Line].Substring(from.Column, to.Column - from.Column);
            var text = new StringBuilder();
            text.Append(_lines[from.Line].AsSpan().Slice(from.Column)).Append('\n');
            for (var i = from.Line + 1; i < to.Line; i++)
                text.Append(_lines[i]).Append('\n');
            return text.Append(_lines[to.Line].AsSpan().Slice(0, to.Column)).ToString();
        }

        /// <summary>Puts something in the place of what is between the two, and says where that ends.</summary>
        public TextPlace Replace(TextPlace from, TextPlace to, string with)
        {
            var before = Text(from, to);
            var end = Put(from, to, with);
            _undone.Clear();
            if (!Join(from, to, before, with))
            {
                _done.Add(new Edit(from, before, with));
                _isTypingOn = before.Length + with.Length == 1 && with != "\n" && before != "\n";
            }

            _remembered += before.Length + with.Length;
            while (_done.Count > MostEdits || (_remembered > MostUndoCharacters && _done.Count > 1))
            {
                _remembered -= _done[0].Before.Length + _done[0].After.Length;
                _done.RemoveAt(0);
            }

            return end;
        }

        /// <summary>What is typed next is undone by itself: the caret was moved.</summary>
        public void Break() => _isTypingOn = false;

        /// <param name="from">Where what came back begins.</param>
        /// <param name="to">And ends.</param>
        public bool Undo(out TextPlace from, out TextPlace to) => Move(_done, _undone, isUndoing: true, out from, out to);

        public bool Redo(out TextPlace from, out TextPlace to) => Move(_undone, _done, isUndoing: false, out from, out to);

        private static TextPlace EndOf(TextPlace from, string text)
        {
            var line = from.Line;
            var column = from.Column;
            foreach (var character in text.AsSpan())
            {
                column = character == '\n' ? 0 : column + 1;
                line += character == '\n' ? 1 : 0;
            }

            return new TextPlace(line, column);
        }

        private bool Move(List<Edit> source, List<Edit> target, bool isUndoing, out TextPlace from, out TextPlace to)
        {
            from = to = default;
            if (source.Count == 0)
                return false;
            var edit = source[source.Count - 1];
            source.RemoveAt(source.Count - 1);
            target.Add(edit);
            var size = edit.Before.Length + edit.After.Length;
            _remembered += isUndoing ? -size : size;
            _isTypingOn = false;
            from = edit.From;
            to = Put(from, EndOf(from, isUndoing ? edit.After : edit.Before), isUndoing ? edit.Before : edit.After);
            return true;
        }

        // Letters typed one after the other, or erased, are one edit, up to the end of a word.
        private bool Join(TextPlace from, TextPlace to, string before, string with)
        {
            if (!_isTypingOn || _done.Count == 0 || before.Length + with.Length != 1 || before == "\n" || with == "\n")
                return false;
            var last = _done[_done.Count - 1];
            if (with.Length == 1 && last.Before.Length == 0 && EndOf(last.From, last.After).Is(from) && (with == " " || last.After[last.After.Length - 1] != ' '))
                _done[_done.Count - 1] = new Edit(last.From, string.Empty, last.After + with);
            else if (before.Length == 1 && last.After.Length == 0 && to.Is(last.From))
                _done[_done.Count - 1] = new Edit(from, before + last.Before, string.Empty);
            else if (before.Length == 1 && last.After.Length == 0 && from.Is(last.From))
                _done[_done.Count - 1] = new Edit(from, last.Before + before, string.Empty);
            else
                return false;
            return true;
        }

        private TextPlace Put(TextPlace from, TextPlace to, string with)
        {
            var end = EndOf(from, with);
            Length += with.Length - LengthBetween(from, to);
            var parts = with.Split('\n');
            var head = _lines[from.Line].Substring(0, from.Column);
            var tail = _lines[to.Line].Substring(to.Column);
            _lines.RemoveRange(from.Line + 1, to.Line - from.Line);
            if (parts.Length == 1)
            {
                _lines[from.Line] = head + with + tail;
                return end;
            }

            _lines[from.Line] = head + parts[0];
            parts[parts.Length - 1] += tail;
            // Those below move once, however many come between.
            var below = new List<string>(_lines.Count - from.Line);
            for (var i = from.Line + 1; i < _lines.Count; i++)
                below.Add(_lines[i]);
            _lines.RemoveRange(from.Line + 1, below.Count);
            for (var i = 1; i < parts.Length; i++)
                _lines.Add(parts[i]);
            _lines.AddRange(below);
            return end;
        }

        private int LengthBetween(TextPlace from, TextPlace to)
        {
            var length = to.Column - from.Column;
            for (var i = from.Line; i < to.Line; i++)
                length += _lines[i].Length + 1;
            return length;
        }

        private sealed class Edit
        {
            public Edit(TextPlace from, string before, string after)
            {
                From = from;
                Before = before;
                After = after;
            }

            public TextPlace From { get; }

            public string Before { get; }

            public string After { get; }
        }
    }
}
