#nullable enable
namespace DotKernel.ConsoleSubsystem
{
    /// <summary>
    /// Bytes from a serial terminal as the characters a keyboard would give (#149): Enter arrives as CR, LF or both,
    /// Backspace as BS or DEL, and an arrow or function key as an escape sequence, which is dropped whole. Pure: tested on the
    /// host.
    /// </summary>
    internal sealed class SerialKeys
    {
        private const byte Escape = 0x1B;

        private State _state;

        private enum State
        {
            Text,
            AfterReturn,
            AfterEscape,
            InSequence,
        }

        /// <summary>Takes a byte; true when it completes a character.</summary>
        public bool Feed(byte value, out char character)
        {
            character = '\0';
            var before = _state;
            _state = State.Text;
            if (value == Escape)
            {
                _state = State.AfterEscape;
                return false;
            }

            if (before == State.AfterEscape)
            {
                // ESC [ and ESC O start a sequence; ESC and anything else is Alt with that key.
                if (value == (byte)'[' || value == (byte)'O')
                    _state = State.InSequence;
                return false;
            }

            if (before == State.InSequence)
            {
                // Parameters, then one final byte from @ to ~ (ECMA-48, 5.4).
                if (value >= 0x20 && value < 0x40)
                    _state = State.InSequence;
                return false;
            }

            if (value == (byte)'\r')
            {
                _state = State.AfterReturn;
                character = '\n';
            }
            else if (value == (byte)'\n')
            {
                if (before == State.AfterReturn)
                    return false;
                character = '\n';
            }
            else if (value == 0x08 || value == 0x7F)
            {
                character = '\b';
            }
            else if (value >= 0x20 && value < 0x7F)
            {
                character = (char)value;
            }

            return character != '\0';
        }
    }
}
