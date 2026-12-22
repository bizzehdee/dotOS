#nullable enable
namespace DotKernel.DebugSubsystem
{
    /// <summary>What a byte completed (<see cref="PacketReader.Feed"/>).</summary>
    internal enum PacketEvent
    {
        None,

        /// <summary>A whole packet with the right checksum, in <see cref="PacketReader.Packet"/>.</summary>
        Packet,

        /// <summary>A packet whose checksum is wrong, or one longer than the reader takes.</summary>
        Damaged,

        /// <summary>The other end did not get the last packet.</summary>
        Resend,

        /// <summary>The interrupt byte, outside any packet.</summary>
        Interrupt,
    }

    /// <summary>
    /// Frames of GDB's remote protocol (#61), a byte at a time from an untrusted line: <c>$data#checksum</c>, acknowledgements,
    /// and the interrupt byte. It never holds more than <see cref="MaxPacket"/> bytes. Anything else between packets is skipped.
    /// </summary>
    internal sealed class PacketReader
    {
        /// <summary>The longest packet it takes, which GDB is told.</summary>
        public const int MaxPacket = 2048;

        private const byte Escape = (byte)'}';
        private const byte EscapeMask = 0x20;

        private readonly char[] _data = new char[MaxPacket];
        private State _state;
        private int _length;
        private bool _tooLong;
        private bool _escaped;
        private byte _sum;
        private int _expected;

        private enum State
        {
            Idle,
            Data,
            FirstDigit,
            SecondDigit,
        }

        /// <summary>The last whole packet's data, unescaped.</summary>
        public string Packet { get; private set; } = string.Empty;

        public PacketEvent Feed(byte value)
        {
            switch (_state)
            {
                case State.Idle:
                    if (value == '$')
                        Begin();
                    return value == '-' ? PacketEvent.Resend : value == 3 ? PacketEvent.Interrupt : PacketEvent.None;
                case State.Data:
                    if (value == '#')
                    {
                        _state = State.FirstDigit;
                        return PacketEvent.None;
                    }

                    // A new packet began inside this one: the end of the old one was lost.
                    if (value == '$')
                    {
                        Begin();
                        return PacketEvent.None;
                    }

                    _sum += value;
                    if (value == Escape && !_escaped)
                    {
                        _escaped = true;
                        return PacketEvent.None;
                    }

                    if (_length == MaxPacket)
                        _tooLong = true;
                    else
                        _data[_length++] = (char)(_escaped ? value ^ EscapeMask : value);
                    _escaped = false;
                    return PacketEvent.None;
                case State.FirstDigit:
                    _expected = Hex.Digit((char)value) << 4;
                    _state = State.SecondDigit;
                    return PacketEvent.None;
                default:
                    _state = State.Idle;
                    var low = Hex.Digit((char)value);
                    if (_expected < 0 || low < 0 || (_expected | low) != _sum || _tooLong)
                        return PacketEvent.Damaged;
                    Packet = new string(_data, 0, _length);
                    return PacketEvent.Packet;
            }
        }

        private void Begin()
        {
            _state = State.Data;
            _length = 0;
            _sum = 0;
            _tooLong = false;
            _escaped = false;
        }
    }

    /// <summary>Hexadecimal as the protocol writes it: lower case, no prefix.</summary>
    internal static class Hex
    {
        private const string Digits = "0123456789abcdef";

        /// <summary>Its value, or -1 for anything but a digit.</summary>
        public static int Digit(char c) =>
            c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;

        /// <summary>The number at <paramref name="at"/>, which moves past it; false with no digit there, or more than 64 bits.</summary>
        public static bool TryParse(string text, ref int at, out ulong value)
        {
            value = 0;
            var start = at;
            while (at < text.Length)
            {
                var digit = Digit(text[at]);
                if (digit < 0)
                    break;
                if (value >> 60 != 0)
                    return false;
                value = value << 4 | (uint)digit;
                at++;
            }

            return at != start;
        }

        public static string Number(ulong value)
        {
            var chars = new char[16];
            var at = chars.Length;
            do
            {
                chars[--at] = Digits[(int)(value & 15)];
                value >>= 4;
            }
            while (value != 0);
            return new string(chars, at, chars.Length - at);
        }

        public static void AppendByte(char[] text, ref int at, byte value)
        {
            text[at++] = Digits[value >> 4];
            text[at++] = Digits[value & 15];
        }

        /// <summary><paramref name="text"/>'s characters as bytes, for console output; '?' for one outside ASCII.</summary>
        public static string Text(string text)
        {
            var chars = new char[text.Length * 2];
            var at = 0;
            for (var i = 0; i < text.Length; i++)
                AppendByte(chars, ref at, text[i] < 0x80 ? (byte)text[i] : (byte)'?');
            return new string(chars);
        }

        /// <summary>The text <paramref name="hex"/> spells; null when it is not pairs of digits.</summary>
        public static string? ToText(string hex)
        {
            if (hex.Length % 2 != 0)
                return null;
            var chars = new char[hex.Length / 2];
            for (var i = 0; i < chars.Length; i++)
            {
                var high = Digit(hex[2 * i]);
                var low = Digit(hex[2 * i + 1]);
                if (high < 0 || low < 0)
                    return null;
                chars[i] = (char)(high << 4 | low);
            }

            return new string(chars);
        }
    }
}
