using System;

namespace DotKernel.Gui
{
    /// <summary>How a character looks in one size: how much of each pixel it covers, 255 for all.</summary>
    public sealed class Glyph
    {
        internal static readonly byte[] Nothing = new byte[0];

        internal Glyph(int left, int top, int width, int height, int advance, byte[] coverage)
        {
            Left = left;
            Top = top;
            Width = width;
            Height = height;
            Advance = advance;
            Coverage = coverage;
        }

        /// <summary>From where the character begins to its first column.</summary>
        public int Left { get; }

        /// <summary>From the line it stands on up to its first row.</summary>
        public int Top { get; }

        public int Width { get; }

        public int Height { get; }

        /// <summary>How far on the next one begins.</summary>
        public int Advance { get; }

        public byte[] Coverage { get; }
    }

    /// <summary>A font in one size. For one thread at a time.</summary>
    public abstract class Font
    {
        /// <summary>From the top of a line to what its letters stand on.</summary>
        public abstract int Ascent { get; }

        /// <summary>From one line's top to the next one's.</summary>
        public abstract int LineHeight { get; }

        /// <summary>The character, or what the font has for one that it does not know.</summary>
        public abstract Glyph Find(int character);

        /// <summary>How much further apart than usual two characters stand; often negative.</summary>
        public virtual int Kern(int left, int right) => 0;

        public int Measure(ReadOnlySpan<char> text)
        {
            var width = 0;
            var before = 0;
            for (var at = 0; at < text.Length;)
            {
                var character = CharacterAt(text, ref at);
                width += Kern(before, character) + Find(character).Advance;
                before = character;
            }

            return width;
        }

        /// <summary>The place between two characters that is nearest to <paramref name="x"/>.</summary>
        public int IndexAt(ReadOnlySpan<char> text, int x)
        {
            var width = 0;
            var before = 0;
            for (var at = 0; at < text.Length;)
            {
                var start = at;
                var character = CharacterAt(text, ref at);
                var step = Kern(before, character) + Find(character).Advance;
                if (x < width + ((step + 1) / 2))
                    return start;
                width += step;
                before = character;
            }

            return text.Length;
        }

        /// <summary>The character at a place, two <c>char</c>s for one beyond the first 65,536, and moves on to the next. Half of a pair is U+FFFD.</summary>
        internal static int CharacterAt(ReadOnlySpan<char> text, ref int at)
        {
            int first = text[at++];
            if (first < 0xD800 || first > 0xDFFF)
                return first;
            if (first > 0xDBFF || at >= text.Length || text[at] < 0xDC00 || text[at] > 0xDFFF)
                return 0xFFFD;
            return 0x10000 + ((first - 0xD800) << 10) + (text[at++] - 0xDC00);
        }
    }
}
