using System.Text;
using DotKernel.DisplaySubsystem;

namespace DotKernel.Tests.Integration.Infrastructure;

/// <summary>What a person sees on a <see cref="Screen"/> that the Display subsystem drew (#94): the console's text, read back by its font, and where the pointer is.</summary>
internal static class ScreenText
{
    private const char Unknown = '\ufffd';
    private static readonly Dictionary<UInt128, char> s_glyphs = Glyphs();

    /// <summary>The rows from the top. What is no letter, such as one with the pointer on it, is U+FFFD; the cursor's place is a space.</summary>
    /// <param name="isInverse">Whether to read only what is dark on light; the rest is then spaces.</param>
    public static string[] Lines(Screen screen, bool isInverse = false)
    {
        var lines = new string[screen.Height / Font.Height];
        var line = new StringBuilder();
        for (var row = 0; row < lines.Length; row++)
        {
            line.Clear();
            for (var column = 0; column < screen.Width / Font.Width; column++)
                line.Append(Read(screen, column * Font.Width, row * Font.Height, isInverse));
            lines[row] = line.ToString().TrimEnd();
        }

        return lines;
    }

    /// <summary>The place of the pointer's tip; null when it is not on the screen or not all of it.</summary>
    public static (int X, int Y)? Pointer(Screen screen)
    {
        var picture = new PointerPicture();
        var rows = new uint[PointerPicture.Height][];
        for (var y = 0; y < rows.Length; y++)
        {
            rows[y] = new uint[PointerPicture.Width];
            picture.CopyRow(0, y, rows[y]);
        }

        for (var y = 0; y <= screen.Height - PointerPicture.Height; y++)
        {
            for (var x = 0; x <= screen.Width - PointerPicture.Width; x++)
            {
                if (IsAt(x, y))
                    return (x, y);
            }
        }

        return null;

        bool IsAt(int left, int top)
        {
            for (var y = 0; y < rows.Length; y++)
            {
                for (var x = 0; x < rows[y].Length; x++)
                {
                    if (rows[y][x] == 0)
                        continue;
                    var (red, green, blue) = screen.At(left + x, top + y);
                    if ((rows[y][x] & 0xFFFFFF) != (uint)(red << 16 | green << 8 | blue))
                        return false;
                }
            }

            return true;
        }
    }

    private static char Read(Screen screen, int left, int top, bool isInverse)
    {
        var bits = UInt128.Zero;
        for (var y = 0; y < Font.Height; y++)
        {
            for (var x = 0; x < Font.Width; x++)
                bits = bits << 1 | (screen.At(left + x, top + y).Green > 0x80 ? 1u : 0u);
        }

        // Nearly all of an inverse letter's cell is light, down to the row that no letter reaches.
        var isLight = (bits & 0xFF) == 0xFF && bits >> 120 == 0xFF;
        if (isInverse)
            return isLight ? s_glyphs.GetValueOrDefault(~bits, Unknown) : ' ';
        return s_glyphs.GetValueOrDefault(isLight ? ~bits : bits, bits >> 24 == 0 ? ' ' : Unknown);
    }

    private static Dictionary<UInt128, char> Glyphs()
    {
        var glyphs = new Dictionary<UInt128, char>();
        for (var letter = ' '; letter <= '~'; letter++)
        {
            var bits = UInt128.Zero;
            for (var y = 0; y < Font.Height; y++)
                bits = bits << 8 | Font.Rows[Font.Offset(letter) + y];
            glyphs.TryAdd(bits, letter);
        }

        return glyphs;
    }
}
