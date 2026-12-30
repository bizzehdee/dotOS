#nullable enable
using DotOS.Interfaces;

namespace DotOS.ConsoleSubsystem
{
    /// <summary>
    /// What is typed at the trusted prompt (#224). An answer is a line of its own, <c>y</c>, <c>n</c>, <c>o</c>, <c>yes</c> or <c>no</c>, and any other line is none: somebody may be in the
    /// middle of a command when the question comes. For the same reason a line does not count when some of it was typed too early. Pure: tested on the host.
    /// </summary>
    internal sealed class PromptLine
    {
        private const int MaxLength = 4;                // one more than the longest answer
        private readonly bool _canBeOnce;
        private string _typed = string.Empty;
        private int _beyond;                            // how many more there are than are kept
        private bool _isEarly;

        public PromptLine(bool canBeOnce) => _canBeOnce = canBeOnce;

        /// <summary>True when this ends a line that is an answer.</summary>
        /// <param name="isEarly">Whether nobody can have read the question yet.</param>
        public bool Type(char character, bool isEarly, out PromptAnswer answer)
        {
            answer = PromptAnswer.No;
            if (character == '\n')
            {
                var isAnswer = !_isEarly && !isEarly && _beyond == 0 && TryRead(_typed, out answer);
                _typed = string.Empty;
                _beyond = 0;
                _isEarly = false;
                return isAnswer;
            }

            _isEarly |= isEarly;
            if (character != '\b')
            {
                if (_typed.Length < MaxLength)
                    _typed += character.ToString();
                else
                    _beyond++;
            }
            else if (_beyond != 0)
                _beyond--;
            else if (_typed.Length != 0)
                _typed = _typed.Substring(0, _typed.Length - 1);
            return false;
        }

        private bool TryRead(string line, out PromptAnswer answer)
        {
            answer = line is "y" or "yes" ? PromptAnswer.Yes : line == "o" ? PromptAnswer.OnlyThisTime : PromptAnswer.No;
            return answer != PromptAnswer.No ? answer == PromptAnswer.Yes || _canBeOnce : line is "n" or "no";
        }
    }
}
