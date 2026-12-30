using System;
using DotKernel.Interfaces;

namespace DotKernel.Gui
{
    /// <summary>Says which part of something is seen, and moves it by the pointer. Its owner moves by keys and wheel.</summary>
    internal sealed class ScrollBar : Widget
    {
        private const int MinThumb = 16;
        private readonly Action _moved;
        private int _grabbedAt = -1;                // where on the thumb

        public ScrollBar(Action moved) => _moved = moved;

        /// <summary>How much there is, and how much is seen of it.</summary>
        public int Total { get; private set; }

        public int Seen { get; private set; }

        /// <summary>What is above of what is seen.</summary>
        public int Position { get; private set; }

        private int Last => Math.Max(0, Total - Seen);

        private int ThumbHeight => Total <= Seen ? Bounds.Height : Math.Min(Bounds.Height, Math.Max(MinThumb, (int)((long)Bounds.Height * Seen / Total)));

        private int ThumbTop => Last == 0 ? 0 : (int)((long)(Bounds.Height - ThumbHeight) * Position / Last);

        public void Set(int total, int seen)
        {
            if (total == Total && seen == Seen)
                return;
            Total = total;
            Seen = seen;
            Position = Math.Min(Position, Last);
            Invalidate();
        }

        /// <summary>True when that is somewhere else than before.</summary>
        public bool MoveTo(int position)
        {
            position = Math.Max(0, Math.Min(Last, position));
            if (position == Position)
                return false;
            Position = position;
            Invalidate();
            _moved();
            return true;
        }

        /// <summary>So little that all of this is seen.</summary>
        public void Show(int from, int to)
        {
            if (from < Position || to - from > Seen)
                MoveTo(from);
            else if (to > Position + Seen)
                MoveTo(to - Seen);
        }

        public override Size Measure(int width) => new Size(Theme.ScrollBar, MinThumb);

        public override void Paint(Canvas canvas)
        {
            canvas.Fill(new Rect(0, 0, Bounds.Width, Bounds.Height), Theme.Button);
            canvas.FillRound(new Rect(2, ThumbTop + 2, Bounds.Width - 4, ThumbHeight - 4), Theme.Radius, _grabbedAt >= 0 ? Theme.Accent : Theme.Edge);
        }

        // Beside the thumb it goes there by a page.
        public override bool PointerDown(int x, int y, Modifiers modifiers)
        {
            if (y < ThumbTop || y >= ThumbTop + ThumbHeight)
            {
                MoveTo(Position + (y < ThumbTop ? -Seen : Seen));
                return false;
            }

            _grabbedAt = y - ThumbTop;
            Invalidate();
            return true;
        }

        public override void PointerMove(int x, int y)
        {
            var way = Bounds.Height - ThumbHeight;
            if (_grabbedAt >= 0 && way > 0)
                MoveTo((int)(((long)(y - _grabbedAt) * Last + (way / 2)) / way));
        }

        public override void PointerUp(int x, int y)
        {
            _grabbedAt = -1;
            Invalidate();
        }
    }
}
