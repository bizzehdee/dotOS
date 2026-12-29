namespace DotKernel.DisplaySubsystem
{
    /// <summary>A rectangle of pixels (#94), empty when it has no width or no height. The right and lower edges are outside it. Pure: tested on the host.</summary>
    internal readonly struct Area
    {
        public Area(int left, int top, int right, int bottom)
        {
            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
        }

        public int Left { get; }

        public int Top { get; }

        public int Right { get; }

        public int Bottom { get; }

        public int Width => Right - Left;

        public int Height => Bottom - Top;

        public bool IsEmpty => Right <= Left || Bottom <= Top;

        public long Pixels => IsEmpty ? 0 : (long)Width * Height;

        public Area Intersect(Area other) => new Area(Larger(Left, other.Left), Larger(Top, other.Top), Smaller(Right, other.Right), Smaller(Bottom, other.Bottom));

        /// <summary>The smallest that has both in it.</summary>
        public Area Union(Area other) =>
            IsEmpty ? other : other.IsEmpty ? this : new Area(Smaller(Left, other.Left), Smaller(Top, other.Top), Larger(Right, other.Right), Larger(Bottom, other.Bottom));

        public bool Contains(Area other) => other.IsEmpty || (Left <= other.Left && Top <= other.Top && Right >= other.Right && Bottom >= other.Bottom);

        public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;

        private static int Smaller(int a, int b) => a < b ? a : b;

        private static int Larger(int a, int b) => a > b ? a : b;
    }
}
