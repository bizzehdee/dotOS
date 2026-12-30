#nullable enable
using System;
using System.Text;
using DotOS.Gui;

namespace DotOS.TerminalSubsystem
{
    /// <summary>
    /// What a terminal shows (#99): lines as they were written, the oldest of which are forgotten. How they are broken into rows is for who shows them, so another width breaks
    /// them anew. It knows newline, return, tab and backspace; escape sequences are left out. A line's number stays the same for as long as it is there. For one thread at a time. Pure:
    /// tested on the host.
    /// </summary>
    internal sealed class TerminalText
    {
        public const int MaxLines = 2000;
        public const int MaxCharacters = 256 * 1024;

        /// <summary>A longer line goes on in the next.</summary>
        public const int MaxLine = 4096;

        private const int TabColumns = 8;

        private readonly string[] _lines = new string[MaxLines];        // without the last; line n is at n % MaxLines
        private readonly char[] _last = new char[MaxLine];
        private int _lastLength;
        private int _characters;                                        // of the lines before the last
        private Sequence _sequence;

        private enum Sequence
        {
            None,
            Escape,
            Parameters,
        }

        /// <summary>The number of the oldest line that is there.</summary>
        public int First { get; private set; }

        /// <summary>The number of the line that is being written.</summary>
        public int Last { get; private set; }

        /// <summary>Where the next character goes in the last line.</summary>
        public int Column { get; private set; }

        public ReadOnlySpan<char> Line(int number) => number == Last ? new ReadOnlySpan<char>(_last).Slice(0, _lastLength) : _lines[number % MaxLines].AsSpan();

        public void Write(string text)
        {
            foreach (var each in text.AsSpan())
                Write(each);
        }

        /// <summary>From one place to another, with <c>\n</c> between lines. What is not there any more is left out.</summary>
        public string Between(TextPlace from, TextPlace to)
        {
            var all = new StringBuilder();
            for (var i = Math.Max(First, from.Line); i <= to.Line && i <= Last; i++)
            {
                var line = Line(i);
                var start = i == from.Line ? Math.Min(from.Column, line.Length) : 0;
                var end = i == to.Line ? Math.Min(to.Column, line.Length) : line.Length;
                if (end > start)
                    all.Append(new string(line.Slice(start, end - start)));
                if (i != to.Line && i != Last)
                    all.Append('\n');
            }

            return all.ToString();
        }

        private void Write(char character)
        {
            if (_sequence != Sequence.None)
            {
                // ESC [, parameters, and a last character from @ to ~; or ESC and one character.
                _sequence = _sequence == Sequence.Escape && character == '[' ? Sequence.Parameters
                    : _sequence == Sequence.Parameters && character is >= ' ' and < '@' ? Sequence.Parameters
                    : Sequence.None;
                return;
            }

            switch (character)
            {
                case '\u001b':
                    _sequence = Sequence.Escape;
                    break;
                case '\n':
                    EndLine();
                    break;
                case '\r':
                    Column = 0;
                    break;
                case '\t':
                    do
                        Put(' ');
                    while (Column % TabColumns != 0);
                    break;
                case '\b':
                    Column = Math.Max(0, Column - 1);
                    break;
                case >= ' ' when character is < '\u007f' or > '\u009f':
                    Put(character);
                    break;
            }
        }

        private void Put(char character)
        {
            if (Column == MaxLine)
                EndLine();
            _last[Column++] = character;
            _lastLength = Math.Max(_lastLength, Column);
        }

        private void EndLine()
        {
            _lines[Last % MaxLines] = new string(_last, 0, _lastLength);
            _characters += _lastLength;
            Last++;
            _lastLength = Column = 0;
            while (Last - First >= MaxLines || _characters > MaxCharacters)
            {
                _characters -= _lines[First % MaxLines].Length;
                _lines[First % MaxLines] = string.Empty;
                First++;
            }
        }
    }
}
