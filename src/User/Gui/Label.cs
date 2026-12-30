using System;
using System.Collections.Generic;

namespace DotKernel.Gui
{
    /// <summary>Text that is only read. What is too long for a line ends with an ellipsis, or goes on below when <see cref="Wraps"/> says so.</summary>
    public sealed class Label : Widget
    {
        private const string Ellipsis = "…";
        private readonly List<string> _lines = new List<string>();
        private string _text;
        private int _width = -1;                    // that the lines are for
        private Font _font;                         // and this

        public Label(string text) => _text = text ?? string.Empty;

        public string Text
        {
            get => _text;
            set
            {
                value ??= string.Empty;
                if (value == _text)
                    return;
                _text = value;
                _width = -1;
                Changed();
            }
        }

        public bool Wraps { get; set; }

        /// <summary>In the font whose characters all have the same width.</summary>
        public bool IsCode { get; set; }

        private Font Font => IsCode ? Theme.Code : Theme.Text;

        public override Size Measure(int width)
        {
            Break(Wraps ? width : Unlimited);
            var widest = 0;
            foreach (var line in _lines)
                widest = Math.Max(widest, Font.Measure(line));
            return new Size(Math.Min(width, widest), _lines.Count * Font.LineHeight);
        }

        public override void Paint(Canvas canvas)
        {
            Break(Wraps ? Bounds.Width : Unlimited);
            var y = Math.Max(0, (Bounds.Height - (_lines.Count * Font.LineHeight)) / 2);
            foreach (var line in _lines)
            {
                PaintCut(canvas, Font, line, new Rect(0, y, Bounds.Width, Font.LineHeight), IsEnabled ? Theme.Foreground : Theme.Faint);
                y += Font.LineHeight;
            }
        }

        /// <summary>One line, with an ellipsis for what does not fit.</summary>
        internal static void PaintCut(Canvas canvas, Font font, string text, Rect area, uint colour)
        {
            if (font.Measure(text) <= area.Width)
            {
                canvas.Text(font, text, area.Left, area.Top, colour);
                return;
            }

            var room = area.Width - font.Measure(Ellipsis);
            var length = 0;
            for (int at = 0, before = 0; at < text.Length; before = length)
            {
                Font.CharacterAt(text, ref at);
                if (font.Measure(text.AsSpan().Slice(0, at)) > room)
                {
                    length = before;
                    break;
                }

                length = at;
            }

            var x = canvas.Text(font, text.AsSpan().Slice(0, length), area.Left, area.Top, colour);
            canvas.Text(font, Ellipsis, x, area.Top, colour);
        }

        private void Break(int width)
        {
            if (_width == width && _font == Font)
                return;
            _width = width;
            _font = Font;
            _lines.Clear();
            foreach (var paragraph in _text.Split('\n'))
            {
                if (width >= Unlimited || Font.Measure(paragraph) <= width)
                {
                    _lines.Add(paragraph);
                    continue;
                }

                var line = string.Empty;
                foreach (var word in paragraph.Split(' '))
                {
                    var longer = line.Length == 0 ? word : line + " " + word;
                    if (line.Length != 0 && Font.Measure(longer) > width)
                    {
                        _lines.Add(line);
                        longer = word;
                    }

                    line = longer;
                }

                _lines.Add(line);
            }
        }
    }
}
