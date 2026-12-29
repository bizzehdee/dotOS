using System;

namespace DotKernel.DisplaySubsystem
{
    /// <summary>The mouse pointer: an arrow whose tip is its place (#94).</summary>
    internal sealed class PointerPicture : IPixels
    {
        public const int Width = 12;
        public const int Height = 19;

        // X is the edge, o the inside.
        private static readonly string[] s_rows =
        {
            "X           ", "XX          ", "XoX         ", "XooX        ", "XoooX       ", "XooooX      ", "XoooooX     ", "XooooooX    ", "XoooooooX   ", "XooooooooX  ",
            "XoooooooooX ", "XooooooXXXXX", "XoooXooX    ", "XooXXooX    ", "XoX  XooX   ", "XX   XooX   ", "X     XooX  ", "      XooX  ", "       XX   ",
        };

        public void CopyRow(int x, int y, Span<uint> into)
        {
            for (var i = 0; i < into.Length; i++)
                into[i] = s_rows[y][x + i] switch { 'X' => 0xFF000000, 'o' => 0xFFFFFFFF, _ => 0 };
        }
    }
}
