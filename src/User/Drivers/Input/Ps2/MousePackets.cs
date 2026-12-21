namespace DotKernel.Drivers.Ps2
{
    /// <summary>
    /// PS/2 mouse packets (#55): three bytes, or four once the IntelliMouse wheel (id 3) or five-button mode (id 4) is
    /// on. A first byte without bit 3 set is out of step and is dropped, which resynchronises the stream.
    /// </summary>
    internal sealed class MousePackets
    {
        private const byte AlwaysSet = 0x08;
        private const byte XSign = 0x10;
        private const byte YSign = 0x20;
        private const byte Overflow = 0xC0;

        private readonly byte[] _packet = new byte[4];
        private readonly int _length;
        private readonly bool _fiveButtons;
        private int _count;

        /// <param name="id">The id the mouse reported after detection: 0 plain, 3 wheel, 4 wheel and five buttons.</param>
        public MousePackets(byte id)
        {
            _length = id == 3 || id == 4 ? 4 : 3;
            _fiveButtons = id == 4;
        }

        public int Length => _length;

        /// <summary>
        /// True when <paramref name="value"/> completes a packet: motion with y growing downwards (the screen's way, the
        /// mouse's reversed), wheel steps with a positive value scrolling down, and buttons as bits (0 left, 1 right,
        /// 2 middle, 3 and 4 the side buttons).
        /// </summary>
        public bool Feed(byte value, out int dx, out int dy, out int wheel, out byte buttons)
        {
            dx = dy = wheel = 0;
            buttons = 0;
            if (_count == 0 && (value & AlwaysSet) == 0)
                return false;
            _packet[_count++] = value;
            if (_count < _length)
                return false;
            _count = 0;

            var flags = _packet[0];
            buttons = (byte)(flags & 0x07);
            if ((flags & Overflow) == 0)
            {
                dx = _packet[1] - ((flags & XSign) != 0 ? 256 : 0);
                dy = -(_packet[2] - ((flags & YSign) != 0 ? 256 : 0));
            }

            if (_length == 4)
            {
                var z = _packet[3] & 0x0F;
                wheel = z >= 8 ? z - 16 : z;
                if (_fiveButtons)
                    buttons |= (byte)((_packet[3] >> 1) & 0x18);
            }

            return true;
        }
    }
}
