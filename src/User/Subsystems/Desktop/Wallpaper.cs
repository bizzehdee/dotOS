namespace DotOS.DesktopSubsystem
{
    /// <summary>The background (#97): from one blue at the top to another at the bottom. Mixed so that no steps show.</summary>
    internal static class Wallpaper
    {
        private const uint Top = 0x1B3A5C;
        private const uint Bottom = 0x0C1622;

        // Of 16: where in each block of four by four pixels the next colour comes first.
        private static readonly byte[] Order = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };

        public static void Paint(uint[] pixels, int width, int height)
        {
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var threshold = Order[(y & 3) * 4 + (x & 3)];
                    pixels[y * width + x] = Mixed(16, y, height, threshold) << 16 | Mixed(8, y, height, threshold) << 8 | Mixed(0, y, height, threshold);
                }
            }
        }

        private static uint Mixed(int shift, int y, int height, byte threshold)
        {
            var top = (int)(Top >> shift & 0xFF);
            var bottom = (int)(Bottom >> shift & 0xFF);
            return (uint)((top * 16 + (bottom - top) * 16 * y / height + threshold) / 16);
        }
    }
}
