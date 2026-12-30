#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Interfaces;

namespace DotOS.DisplaySubsystem
{
    /// <summary>
    /// What Display itself asks the person (#98), over the whole screen, which no app can cover: a panel with lines of text in the console's font, and buttons below them.
    /// It gets all keys and clicks while it is there. For one thread at a time. Pure: tested on the host.
    /// </summary>
    internal abstract class Cover : IPixels
    {
        /// <summary>Everything is on a grid of letters, from the corner of the screen on.</summary>
        private const int MostColumns = 72;
        private const int Margin = 3;                       // letters beside the text
        private const int ButtonPadding = 2;

        private const uint Backdrop = 0xFF0A0E12;
        private const uint Paper = 0xFF20303F;
        private const uint Ink = 0xFFE8ECF0;
        private const uint RestingInk = 0xFF9AA4AE;
        private const uint ButtonPaper = 0xFF34485C;

        private readonly int _columns;
        private readonly int _screenColumns;
        private readonly int _screenRows;
        private readonly List<Line> _lines = new List<Line>();
        private readonly List<Button> _buttons = new List<Button>();
        private Area _panel;                                // in letters
        private int _chosen;
        private int _pressed = -1;
        private Area _changed;

        protected Cover(int width, int height)
        {
            _screenColumns = width / Font.Width;
            _screenRows = height / Font.Height;
            _columns = Math.Max(1, Math.Min(MostColumns, _screenColumns - 2));
            _changed = new Area(0, 0, width, height);
        }

        /// <summary>The pixels that have changed since this was asked last.</summary>
        public Area TakeChanged()
        {
            var changed = _changed;
            _changed = default;
            return changed;
        }

        /// <summary>A key that was pressed, or is held.</summary>
        public virtual void Key(KeyCode code, char character, bool isFirst)
        {
            if (code is KeyCode.Tab or KeyCode.Left or KeyCode.Right && _buttons.Count != 0)
                Choose((_chosen + (code == KeyCode.Left ? _buttons.Count - 1 : 1)) % _buttons.Count);
            else if (code == KeyCode.Enter && isFirst && _chosen < _buttons.Count)
                Push(_chosen);
        }

        /// <summary>The first button of the mouse, at a pixel.</summary>
        public void Press(int x, int y, bool isDown)
        {
            var at = -1;
            for (var i = 0; i < _buttons.Count; i++)
            {
                if (_buttons[i].Area.Contains(x / Font.Width, y / Font.Height))
                    at = i;
            }

            if (isDown)
            {
                _pressed = at;
                if (at >= 0)
                    Choose(at);
            }
            else if (_pressed >= 0)
            {
                var pressed = _pressed;
                _pressed = -1;
                if (pressed == at)
                    Push(at);
            }
        }

        /// <summary>Four times a second.</summary>
        public virtual void Tick()
        {
        }

        public void CopyRow(int x, int y, Span<uint> into)
        {
            var row = y / Font.Height;
            for (var i = 0; i < into.Length;)
            {
                var column = (x + i) / Font.Width;
                var bit = (x + i) % Font.Width;
                var letter = LetterAt(column, row, out var ink, out var paper);
                uint bits = Font.Rows[Font.Offset(letter) + y % Font.Height];
                for (; bit < Font.Width && i < into.Length; bit++)
                    into[i++] = (bits >> (Font.Width - 1 - bit) & 1) != 0 ? ink : paper;
            }
        }

        /// <summary>A button was pushed, by key or mouse.</summary>
        protected abstract void Push(int button);

        /// <summary>Everything anew. The first line is the title.</summary>
        /// <param name="buttons">Of which <paramref name="chosen"/> is pushed by Enter.</param>
        protected void Show(string title, string[] text, string[] buttons, int chosen, bool areResting)
        {
            var before = _panel;
            _lines.Clear();
            _buttons.Clear();
            _pressed = -1;
            _chosen = chosen;
            var room = Math.Max(1, _columns - 2 * Margin);
            _lines.Add(new Line(title, true));
            foreach (var each in text)
            {
                _lines.Add(new Line(string.Empty, false));
                Wrap(each, room);
            }

            var rows = _lines.Count + 2 + (buttons.Length == 0 ? 0 : 2);
            var left = Math.Max(0, (_screenColumns - _columns) / 2);
            var top = Math.Max(0, (_screenRows - rows) / 2);
            _panel = new Area(left, top, left + _columns, top + rows);
            var right = _panel.Right - Margin;
            for (var i = buttons.Length - 1; i >= 0; i--)
            {
                var area = new Area(right - buttons[i].Length - 2 * ButtonPadding, _panel.Bottom - 2, right, _panel.Bottom - 1);
                _buttons.Insert(0, new Button(buttons[i], area, areResting));
                right = area.Left - ButtonPadding;
            }

            Touch(before.Union(_panel));
        }

        private void Choose(int button)
        {
            if (_chosen == button)
                return;
            _chosen = button;
            Touch(_panel);
        }

        private void Touch(Area letters) =>
            _changed = _changed.Union(new Area(letters.Left * Font.Width, letters.Top * Font.Height, letters.Right * Font.Width, letters.Bottom * Font.Height));

        // Between words, or within one that is longer than a line. All of it is shown.
        private void Wrap(string text, int room)
        {
            while (text.Length > room)
            {
                var end = room;
                while (end > 0 && text[end] != ' ')
                    end--;
                if (end == 0)
                    end = room;
                _lines.Add(new Line(text.Substring(0, end), false));
                text = text.Substring(end < text.Length && text[end] == ' ' ? end + 1 : end);
            }

            _lines.Add(new Line(text, false));
        }

        private char LetterAt(int column, int row, out uint ink, out uint paper)
        {
            ink = Ink;
            paper = Backdrop;
            if (!_panel.Contains(column, row))
                return ' ';
            paper = Paper;
            for (var i = 0; i < _buttons.Count; i++)
            {
                var button = _buttons[i];
                if (!button.Area.Contains(column, row))
                    continue;
                var isChosen = i == _chosen && !button.IsResting;
                ink = isChosen ? Paper : button.IsResting ? RestingInk : Ink;
                paper = isChosen ? Ink : ButtonPaper;
                return At(button.Text, column - button.Area.Left - ButtonPadding);
            }

            var line = row - _panel.Top;
            if (line >= _lines.Count)
                return ' ';
            if (_lines[line].IsTitle)
            {
                ink = Paper;
                paper = Ink;
            }

            return At(_lines[line].Text, column - _panel.Left - (_lines[line].IsTitle ? 1 : Margin));
        }

        private static char At(string text, int index) => index >= 0 && index < text.Length ? text[index] : ' ';

        private readonly struct Line
        {
            public Line(string text, bool isTitle)
            {
                Text = text;
                IsTitle = isTitle;
            }

            public string Text { get; }

            public bool IsTitle { get; }
        }

        private readonly struct Button
        {
            public Button(string text, Area area, bool isResting)
            {
                Text = text;
                Area = area;
                IsResting = isResting;
            }

            public string Text { get; }

            public Area Area { get; }

            /// <summary>It cannot be pushed yet.</summary>
            public bool IsResting { get; }
        }
    }
}
