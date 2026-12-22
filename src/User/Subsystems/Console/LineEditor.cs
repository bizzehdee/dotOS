#nullable enable

namespace DotKernel.ConsoleSubsystem
{
    /// <summary>
    /// One line being typed (#56): printable characters append, backspace removes the last, Enter ends the line. Other
    /// control characters are ignored, and a line stops growing at <see cref="MaxLength"/>. Not thread-safe.
    /// </summary>
    internal sealed class LineEditor
    {
        public const int MaxLength = 256;

        private readonly char[] _line = new char[MaxLength];
        private int _length;

        /// <summary>Whether the last character fed changed the line or ended it, so it is worth echoing.</summary>
        public bool Changed { get; private set; }

        /// <summary>Takes a typed character; the finished line when it was Enter, otherwise null.</summary>
        public string? Feed(char character)
        {
            Changed = true;
            switch (character)
            {
                case '\n':
                    var line = new string(_line, 0, _length);
                    _length = 0;
                    return line;
                case '\b':
                    if (_length > 0)
                        _length--;
                    else
                        Changed = false;
                    return null;
                default:
                    if (character >= ' ' && character != '\u007F' && _length < MaxLength)
                        _line[_length++] = character;
                    else
                        Changed = false;
                    return null;
            }
        }
    }
}
