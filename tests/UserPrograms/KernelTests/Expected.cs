using System;
using DotOS.User.Runtime;

namespace DotOS.Tests.KernelTests
{
    /// <summary>Compares what a file of cases wrote here with what it wrote on .NET (#120, #231).</summary>
    internal static class Expected
    {
        /// <summary>Says which line is the first that is another.</summary>
        public static bool Is(string test, string text, string right)
        {
            var found = text.AsSpan();
            var expected = right.AsSpan();
            while (found.Length != 0 || expected.Length != 0)
            {
                var line = NextLine(ref found);
                var other = NextLine(ref expected);
                if (!line.SequenceEqual(other))
                {
                    Debug.Print(test + ": is        " + new string(line));
                    Debug.Print(test + ": should be " + new string(other));
                    return false;
                }
            }

            return true;
        }

        private static ReadOnlySpan<char> NextLine(ref ReadOnlySpan<char> text)
        {
            var end = 0;
            while (end < text.Length && text[end] != '\n')
                end++;
            var line = text.Slice(0, end);
            text = text.Slice(end < text.Length ? end + 1 : end);
            return line;
        }
    }
}
