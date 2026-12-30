using System;
using System.Collections.Generic;

namespace DotKernel.Gui
{
    /// <summary>A widget that has others in a list.</summary>
    public abstract class Panel : Widget
    {
        private readonly List<Widget> _children = new List<Widget>();

        /// <summary>From its edge to what is in it; the theme's when it is negative.</summary>
        public int Padding { get; set; }

        /// <summary>Between two of them; the theme's when it is negative.</summary>
        public int Spacing { get; set; } = -1;

        public override int ChildCount => _children.Count;

        protected int Between => Spacing < 0 ? Theme.Space : Spacing;

        protected int Around => Padding < 0 ? Theme.Space : Padding;

        public override Widget ChildAt(int index) => _children[index];

        public override void Paint(Canvas canvas)
        {
        }

        public void Remove(Widget child)
        {
            var at = _children.IndexOf(child);
            if (at < 0)
                return;
            Abandon(child);
            _children.RemoveAt(at);
            Removed(at);
        }

        protected void Append(Widget child)
        {
            Adopt(child);
            _children.Add(child);
        }

        protected virtual void Removed(int index)
        {
        }
    }

    /// <summary>Widgets below one another, or side by side. What is left over is shared by those that fill.</summary>
    public sealed class Stack : Panel
    {
        private readonly bool _isAcross;
        private readonly List<bool> _fills = new List<bool>();

        private Stack(bool isAcross) => _isAcross = isAcross;

        public static Stack Down() => new Stack(false);

        public static Stack Across() => new Stack(true);

        /// <param name="fills">It takes the room that the others leave.</param>
        public Stack Add(Widget child, bool fills = false)
        {
            Append(child);
            _fills.Add(fills);
            return this;
        }

        public override Size Measure(int width)
        {
            var room = Math.Max(0, width - (2 * Around));
            var along = 0;
            var across = 0;
            var count = 0;
            for (var i = 0; i < ChildCount; i++)
            {
                if (!ChildAt(i).IsVisible)
                    continue;
                var size = ChildAt(i).Measure(room);
                along += _isAcross ? size.Width : size.Height;
                across = Math.Max(across, _isAcross ? size.Height : size.Width);
                count++;
            }

            along += (Math.Max(0, count - 1) * Between) + (2 * Around);
            across += 2 * Around;
            return _isAcross ? new Size(along, across) : new Size(across, along);
        }

        protected override void Removed(int index) => _fills.RemoveAt(index);

        protected override void Arrange()
        {
            var inside = new Rect(0, 0, Bounds.Width, Bounds.Height).Inset(Around);
            var left = _isAcross ? inside.Width : inside.Height;
            var filling = 0;
            var isFirst = true;
            for (var i = 0; i < ChildCount; i++)
            {
                if (!ChildAt(i).IsVisible)
                    continue;
                left -= isFirst ? 0 : Between;
                isFirst = false;
                if (_fills[i])
                    filling++;
                else
                    left -= Along(i, inside.Width);
            }

            left = Math.Max(0, left);
            var at = _isAcross ? inside.Left : inside.Top;
            for (var i = 0; i < ChildCount; i++)
            {
                if (!ChildAt(i).IsVisible)
                    continue;
                int length;
                if (_fills[i])
                {
                    length = left / filling;
                    left -= length;
                    filling--;
                }
                else
                {
                    length = Along(i, inside.Width);
                }

                ChildAt(i).Place(_isAcross ? new Rect(at, inside.Top, length, inside.Height) : new Rect(inside.Left, at, inside.Width, length));
                at += length + Between;
            }
        }

        private int Along(int index, int width)
        {
            var size = ChildAt(index).Measure(width);
            return _isAcross ? Math.Min(width, size.Width) : size.Height;
        }
    }

    /// <summary>Widgets in rows and columns, row by row. A column is as wide as its widest, or fills; a row as high as its highest.</summary>
    public sealed class Grid : Panel
    {
        private readonly bool[] _fills;

        /// <param name="fills">For each column, whether it takes the room that the others leave.</param>
        public Grid(params bool[] fills) => _fills = fills;

        public Grid Add(Widget child)
        {
            Append(child);
            return this;
        }

        public override Size Measure(int width)
        {
            var columns = Columns(Math.Max(0, width - (2 * Around)), isWhole: false);
            var wide = (2 * Around) + (Math.Max(0, columns.Length - 1) * Between);
            foreach (var column in columns)
                wide += column;
            var high = 2 * Around;
            for (var first = 0; first < ChildCount; first += columns.Length)
                high += RowHeight(first, columns) + (first == 0 ? 0 : Between);
            return new Size(wide, high);
        }

        protected override void Arrange()
        {
            var columns = Columns(Math.Max(0, Bounds.Width - (2 * Around)), isWhole: true);
            var y = Around;
            for (var first = 0; first < ChildCount; first += columns.Length)
            {
                var height = RowHeight(first, columns);
                var x = Around;
                for (var i = 0; i < columns.Length && first + i < ChildCount; i++)
                {
                    ChildAt(first + i).Place(new Rect(x, y, columns[i], height));
                    x += columns[i] + Between;
                }

                y += height + Between;
            }
        }

        // The columns' widths, with those that fill as wide as there is room when it is for all of it.
        private int[] Columns(int width, bool isWhole)
        {
            var columns = new int[_fills.Length];
            for (var i = 0; i < ChildCount; i++)
            {
                var column = i % columns.Length;
                if (ChildAt(i).IsVisible && !(isWhole && _fills[column]))
                    columns[column] = Math.Max(columns[column], ChildAt(i).Measure(width).Width);
            }

            if (!isWhole)
                return columns;
            var left = width - ((columns.Length - 1) * Between);
            var filling = 0;
            for (var i = 0; i < columns.Length; i++)
            {
                left -= columns[i];
                filling += _fills[i] ? 1 : 0;
            }

            for (var i = 0; i < columns.Length; i++)
            {
                if (!_fills[i])
                    continue;
                columns[i] = Math.Max(0, left / filling);
                left -= columns[i];
                filling--;
            }

            return columns;
        }

        private int RowHeight(int first, int[] columns)
        {
            var height = 0;
            for (var i = 0; i < columns.Length && first + i < ChildCount; i++)
            {
                if (ChildAt(first + i).IsVisible)
                    height = Math.Max(height, ChildAt(first + i).Measure(columns[i]).Height);
            }

            return height;
        }
    }
}
