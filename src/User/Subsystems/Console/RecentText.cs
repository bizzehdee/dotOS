using System;

namespace DotKernel.ConsoleSubsystem
{
    /// <summary>The last text that was written (#94), for a screen that comes later or again. For one thread at a time. Pure: tested on the host.</summary>
    internal sealed class RecentText
    {
        public const int Capacity = 16 * 1024;

        private readonly char[] _text = new char[Capacity];
        private int _next;
        private bool _isFull;

        public void Add(string text)
        {
            foreach (var each in text.AsSpan())
            {
                _text[_next] = each;
                _next = (_next + 1) % Capacity;
                _isFull |= _next == 0;
            }
        }

        /// <summary>
        /// All of it, the oldest first; where some was lost it begins with a whole line, so that no sequence is cut in two. Empty when no line ends in it.
        /// </summary>
        public string Read()
        {
            var all = new char[_isFull ? Capacity : _next];
            for (var i = 0; i < all.Length; i++)
                all[i] = _text[_isFull ? (_next + i) % Capacity : i];
            var start = 0;
            while (_isFull && start < all.Length && all[start++] != '\n')
            {
            }

            return new string(all, start, all.Length - start);
        }
    }
}
