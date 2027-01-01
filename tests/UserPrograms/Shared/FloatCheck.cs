#nullable enable
using System;

namespace DotOS.Tests
{
    /// <summary>
    /// Writes, reads and converts some thousand numbers (#121) and makes one number of all the results. The host tests run it with .NET's own <c>double</c> and
    /// <c>float</c>, the kernel tests with the corlib's on each architecture: both have to come to <see cref="Expected"/>.
    /// </summary>
    public static class FloatCheck
    {
        public const ulong Expected = 8527075361717261438;

        private static readonly string[] s_formats = ["", "G17", "F3", "E4", "g5", "F0", "R"];

        public static ulong Run()
        {
            ulong hash = 14695981039346656037;
            var random = 0x9E37_79B9_7F4A_7C15UL;
            for (var i = 0; i < 3000; i++)
            {
                random ^= random >> 12;
                random ^= random << 25;
                random ^= random >> 27;
                // A whole number divided by another has digits without end, and every size comes up by multiplying.
                var size = (double)(long)(random >> (1 + i % 60)) / (1 + i % 97);
                for (var j = i % 40; j > 20; j--)
                    size *= i % 2 == 0 ? 1e15 : 1e-15;
                var value = i % 5 == 0 ? -size : size;
                var narrow = (float)value;
                var format = s_formats[i % s_formats.Length];
                var text = value.ToString(format, null);
                Add(ref hash, text);
                Add(ref hash, narrow.ToString(format, null));
                if (!double.TryParse(text, out var back) || ((format is "" or "G17" or "R") && back != value))
                    return 1;
                Add(ref hash, back.ToString(string.Empty, null));
                if (size < 2_000_000_000)
                    Add(ref hash, checked((int)value).ToString() + checked((uint)size).ToString());
                if (size < 9e18)
                    Add(ref hash, checked((long)value).ToString());
                if (size < 18e18)
                    Add(ref hash, checked((ulong)size).ToString());
            }

            return hash;
        }

        // FNV-1a.
        private static void Add(ref ulong hash, string text)
        {
            for (var i = 0; i < text.Length; i++)
                hash = (hash ^ text[i]) * 1099511628211;
        }
    }
}
