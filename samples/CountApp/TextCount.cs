namespace DotOS.Samples.CountApp
{
    /// <summary>What both the terminal and the window show.</summary>
    public static class TextCount
    {
        /// <summary>For example "2 lines, 5 words, 27 characters".</summary>
        public static string Describe(string text)
        {
            var lines = text.Length == 0 ? 0 : 1;
            var words = 0;
            var isInWord = false;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n')
                    lines++;
                var isSpace = char.IsWhiteSpace(text[i]);
                if (!isSpace && !isInWord)
                    words++;
                isInWord = !isSpace;
            }

            return Say(lines, "line") + ", " + Say(words, "word") + ", " + Say(text.Length, "character");
        }

        private static string Say(int count, string what) => $"{count} {what}{(count == 1 ? string.Empty : "s")}";
    }
}
