using System;

namespace DotKernel.Gui
{
    /// <summary>A rectangle of pixels, empty when it has no width or no height. The right and lower edges are outside it.</summary>
    public readonly struct Rect
    {
        public Rect(int left, int top, int width, int height)
        {
            Left = left;
            Top = top;
            Width = width;
            Height = height;
        }

        public int Left { get; }

        public int Top { get; }

        public int Width { get; }

        public int Height { get; }

        public int Right => Left + Width;

        public int Bottom => Top + Height;

        public bool IsEmpty => Width <= 0 || Height <= 0;

        public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;

        public Rect Intersect(Rect other)
        {
            var left = Math.Max(Left, other.Left);
            var top = Math.Max(Top, other.Top);
            return new Rect(left, top, Math.Max(0, Math.Min(Right, other.Right) - left), Math.Max(0, Math.Min(Bottom, other.Bottom) - top));
        }

        /// <summary>The smallest that has both in it.</summary>
        public Rect Union(Rect other)
        {
            if (IsEmpty)
                return other;
            if (other.IsEmpty)
                return this;
            var left = Math.Min(Left, other.Left);
            var top = Math.Min(Top, other.Top);
            return new Rect(left, top, Math.Max(Right, other.Right) - left, Math.Max(Bottom, other.Bottom) - top);
        }

        public Rect Offset(int x, int y) => new Rect(Left + x, Top + y, Width, Height);

        /// <summary>Smaller by this much on each side; larger when it is negative.</summary>
        public Rect Inset(int by) => Inset(by, by);

        public Rect Inset(int x, int y) => new Rect(Left + x, Top + y, Math.Max(0, Width - (2 * x)), Math.Max(0, Height - (2 * y)));

        public bool Is(Rect other) => Left == other.Left && Top == other.Top && Width == other.Width && Height == other.Height;
    }

    public readonly struct Size
    {
        public Size(int width, int height)
        {
            Width = width;
            Height = height;
        }

        public int Width { get; }

        public int Height { get; }
    }
}
