using DotKernel.Abi;

namespace DotKernel.Gui
{
    /// <summary>A picture to draw: its pixels row by row, 0xAARRGGBB, where 0xFF for AA is opaque.</summary>
    public sealed class Picture
    {
        private Picture(int width, int height, uint[] pixels)
        {
            Width = width;
            Height = height;
            Pixels = pixels;
        }

        public int Width { get; }

        public int Height { get; }

        public uint[] Pixels { get; }

        /// <summary><see cref="Status.InvalidArgument"/> unless there are exactly as many pixels as the size says.</summary>
        public static Status Create(int width, int height, uint[] pixels, out Picture picture)
        {
            var isRight = width > 0 && height > 0 && pixels != null && (long)width * height == pixels.Length;
            picture = isRight ? new Picture(width, height, pixels) : null;
            return isRight ? Status.Ok : Status.InvalidArgument;
        }
    }
}
