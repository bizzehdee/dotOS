#nullable enable
namespace DotOS.ConsoleSubsystem
{
    /// <summary>
    /// The trusted prompt's marker (#60, plan §14.1): inverse video (<c>ESC [7m</c>), which frames the prompt and which Console
    /// takes out of every other write with <see cref="Clean"/>, so nothing but the prompt can draw it. Pure: tested on the host.
    /// </summary>
    internal static class TrustedPrompt
    {
        /// <summary>What only the prompt may write.</summary>
        public const string Marker = "\u001b[7m";

        /// <summary>The prompt's frame: the marker, the label, then normal video.</summary>
        public const string Frame = Marker + "[ dotOS trusted prompt ]\u001b[0m";

        /// <summary><paramref name="text"/> with every copy of the marker taken out, including one that removing another makes.</summary>
        public static string Strip(string text)
        {
            var index = Find(text);
            while (index >= 0)
            {
                text = text.Substring(0, index) + text.Substring(index + Marker.Length);
                index = Find(text);
            }

            return text;
        }

        /// <summary>
        /// What an ordinary write may show (#149): <paramref name="text"/> without the marker, and without any control character
        /// but newline and tab. Many sequences give inverse video or move the cursor (<c>ESC [0;7m</c>), so none gets through.
        /// </summary>
        public static string Clean(string text)
        {
            text = Strip(text);
            var kept = new char[text.Length];
            var count = 0;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '\n' || c == '\t' || (c >= ' ' && c < '\u007F') || c > '\u009F')
                    kept[count++] = c;
            }

            return count == text.Length ? text : new string(kept, 0, count);
        }

        // Ordinal, by hand: a culture-aware IndexOf ignores control characters such as ESC and would match in the wrong place.
        private static int Find(string text)
        {
            for (var i = 0; i + Marker.Length <= text.Length; i++)
            {
                var match = true;
                for (var j = 0; j < Marker.Length && match; j++)
                    match = text[i + j] == Marker[j];
                if (match)
                    return i;
            }

            return -1;
        }

        /// <summary>The prompt's line for <paramref name="question"/>, itself stripped of the marker.</summary>
        public static string Line(string question, bool canBeOnce = false) => Frame + " " + Clean(question) + (canBeOnce ? " (y/n, or o for only this time) " : " (y/n) ");
    }
}
