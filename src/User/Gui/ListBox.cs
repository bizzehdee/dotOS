using System;
using System.Collections.Generic;
using DotKernel.Interfaces;

namespace DotKernel.Gui
{
    /// <summary>Lines of text, of which one can be chosen. Only those in sight cost anything to paint.</summary>
    public sealed class ListBox : Widget
    {
        private const int WheelLines = 3;
        private const ulong DoubleClickNanoseconds = 400_000_000;

        private readonly List<string> _items = new List<string>();
        private readonly ScrollBar _bar;
        private readonly int _rows;
        private int _selected = -1;
        private ulong _clickedAt;
        private int _clicked = -1;

        /// <param name="rows">How many it would like to show at once.</param>
        public ListBox(int rows = 8)
        {
            _rows = rows;
            _bar = new ScrollBar(Invalidate);
            Adopt(_bar);
        }

        /// <summary>The person chose another one.</summary>
        public Action SelectionChanged { get; set; }

        /// <summary>Enter was pressed, or the chosen one clicked twice.</summary>
        public Action Activated { get; set; }

        public int Count => _items.Count;

        /// <summary>-1 for none.</summary>
        public int SelectedIndex
        {
            get => _selected;
            set
            {
                _selected = value >= 0 && value < _items.Count ? value : -1;
                ShowSelected();
                Invalidate();
            }
        }

        public string Selected => _selected < 0 ? null : _items[_selected];

        public override bool CanFocus => true;

        public override int ChildCount => 1;

        private int RowHeight => Theme.Text.LineHeight + 4;

        public string this[int index] => _items[index];

        public override Widget ChildAt(int index) => _bar;

        /// <summary>Others in place of all that it has, none of them chosen.</summary>
        public void Set(IEnumerable<string> items)
        {
            _items.Clear();
            _items.AddRange(items);
            _selected = _clicked = -1;
            if (Surface != null)
                Arrange();
            _bar.MoveTo(0);
            Changed();
        }

        public void Add(string item)
        {
            _items.Add(item);
            Changed();
        }

        public override Size Measure(int width)
        {
            var widest = 0;
            foreach (var item in _items)
                widest = Math.Max(widest, Theme.Text.Measure(item));
            return new Size(Math.Min(width, widest + (2 * Theme.Space) + Theme.ScrollBar + 2), (_rows * RowHeight) + 2);
        }

        public override void Paint(Canvas canvas)
        {
            var all = new Rect(0, 0, Bounds.Width, Bounds.Height);
            canvas.Fill(all, Theme.Field);
            canvas.Frame(all, HasFocus ? Theme.Accent : Theme.Edge);
            var clip = canvas.Narrow(all.Inset(1));
            var width = Bounds.Width - 2 - Theme.ScrollBar;
            for (var i = _bar.Position / RowHeight; i < _items.Count && (i * RowHeight) - _bar.Position < Bounds.Height; i++)
            {
                var row = new Rect(1, 1 + (i * RowHeight) - _bar.Position, width, RowHeight);
                var isSelected = i == _selected;
                if (isSelected)
                    canvas.Fill(row, HasFocus ? Theme.Accent : Theme.ButtonHeld);
                var colour = !IsEnabled ? Theme.Faint : isSelected && HasFocus ? Theme.OnAccent : Theme.Foreground;
                Label.PaintCut(canvas, Theme.Text, _items[i], new Rect(row.Left + Theme.Space, row.Top + 2, width - (2 * Theme.Space), Theme.Text.LineHeight), colour);
            }

            canvas.Restore(clip);
        }

        public override bool KeyDown(KeyPress key)
        {
            var page = Math.Max(1, (Bounds.Height / RowHeight) - 1);
            switch (key.Code)
            {
                case KeyCode.Up:
                    Choose(_selected < 0 ? 0 : _selected - 1);
                    return true;
                case KeyCode.Down:
                    Choose(_selected + 1);
                    return true;
                case KeyCode.PageUp:
                    Choose(_selected - page);
                    return true;
                case KeyCode.PageDown:
                    Choose(_selected + page);
                    return true;
                case KeyCode.Home:
                    Choose(0);
                    return true;
                case KeyCode.End:
                    Choose(_items.Count - 1);
                    return true;
                case KeyCode.Enter when _selected >= 0 && Activated != null:
                    Activated();
                    return true;
                default:
                    return false;
            }
        }

        public override bool PointerDown(int x, int y, Modifiers modifiers)
        {
            var row = (y - 1 + _bar.Position) / RowHeight;
            if (row < 0 || row >= _items.Count)
                return false;
            var now = User.Runtime.Clock.MonotonicNanoseconds;
            var isSecond = row == _clicked && row == _selected && now - _clickedAt < DoubleClickNanoseconds;
            _clicked = isSecond ? -1 : row;
            _clickedAt = now;
            Choose(row);
            if (isSecond)
                Activated?.Invoke();
            return false;
        }

        public override bool Wheel(int steps) => _bar.MoveTo(_bar.Position + (steps * WheelLines * RowHeight));

        protected override void Arrange()
        {
            _bar.Set(_items.Count * RowHeight, Math.Max(0, Bounds.Height - 2));
            _bar.Place(new Rect(Bounds.Width - 1 - Theme.ScrollBar, 1, Theme.ScrollBar, Math.Max(0, Bounds.Height - 2)));
        }

        private void Choose(int index)
        {
            index = Math.Min(_items.Count - 1, Math.Max(0, index));
            if (index == _selected)
                return;
            _selected = index;
            ShowSelected();
            Invalidate();
            SelectionChanged?.Invoke();
        }

        private void ShowSelected()
        {
            if (_selected >= 0 && Surface != null)
                _bar.Show(_selected * RowHeight, (_selected + 1) * RowHeight);
        }
    }
}
