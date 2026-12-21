using DotKernel.Interfaces;

namespace DotKernel.Drivers.Ps2
{
    /// <summary>
    /// Scan code set 2, untranslated (#55), byte by byte to key presses and releases. <c>E0</c> starts an extended code,
    /// <c>F0</c> a release; Pause's eight-byte <c>E1</c> sequence and Print Screen's fake shifts (<c>E0 12</c>,
    /// <c>E0 59</c>) are swallowed; codes with no <see cref="KeyCode"/> give none.
    /// </summary>
    internal sealed class ScanCodeSet2
    {
        private const byte Extended = 0xE0;
        private const byte Release = 0xF0;
        private const byte PauseStart = 0xE1;
        private const int PauseLength = 8;

        private bool _extended;
        private bool _release;
        private int _pauseLeft;

        /// <summary>True when <paramref name="value"/> completes a key with a code; then <paramref name="code"/> and <paramref name="down"/> say which.</summary>
        public bool Feed(byte value, out KeyCode code, out bool down)
        {
            code = KeyCode.None;
            down = false;
            if (_pauseLeft > 0)
            {
                _pauseLeft--;
                return false;
            }

            switch (value)
            {
                case PauseStart:
                    _pauseLeft = PauseLength - 1;
                    return false;
                case Extended:
                    _extended = true;
                    return false;
                case Release:
                    _release = true;
                    return false;
            }

            code = _extended ? ExtendedCode(value) : BaseCode(value);
            down = !_release;
            _extended = _release = false;
            return code != KeyCode.None;
        }

        private static KeyCode BaseCode(byte value) => value switch
        {
            0x1C => KeyCode.A, 0x32 => KeyCode.B, 0x21 => KeyCode.C, 0x23 => KeyCode.D, 0x24 => KeyCode.E, 0x2B => KeyCode.F,
            0x34 => KeyCode.G, 0x33 => KeyCode.H, 0x43 => KeyCode.I, 0x3B => KeyCode.J, 0x42 => KeyCode.K, 0x4B => KeyCode.L,
            0x3A => KeyCode.M, 0x31 => KeyCode.N, 0x44 => KeyCode.O, 0x4D => KeyCode.P, 0x15 => KeyCode.Q, 0x2D => KeyCode.R,
            0x1B => KeyCode.S, 0x2C => KeyCode.T, 0x3C => KeyCode.U, 0x2A => KeyCode.V, 0x1D => KeyCode.W, 0x22 => KeyCode.X,
            0x35 => KeyCode.Y, 0x1A => KeyCode.Z,
            0x16 => KeyCode.D1, 0x1E => KeyCode.D2, 0x26 => KeyCode.D3, 0x25 => KeyCode.D4, 0x2E => KeyCode.D5,
            0x36 => KeyCode.D6, 0x3D => KeyCode.D7, 0x3E => KeyCode.D8, 0x46 => KeyCode.D9, 0x45 => KeyCode.D0,
            0x5A => KeyCode.Enter, 0x76 => KeyCode.Escape, 0x66 => KeyCode.Backspace, 0x0D => KeyCode.Tab, 0x29 => KeyCode.Space,
            0x4E => KeyCode.Minus, 0x55 => KeyCode.Equal, 0x54 => KeyCode.LeftBracket, 0x5B => KeyCode.RightBracket,
            0x5D => KeyCode.Backslash, 0x4C => KeyCode.Semicolon, 0x52 => KeyCode.Apostrophe, 0x0E => KeyCode.Grave,
            0x41 => KeyCode.Comma, 0x49 => KeyCode.Period, 0x4A => KeyCode.Slash, 0x58 => KeyCode.CapsLock,
            0x61 => KeyCode.NonUsBackslash,
            0x05 => KeyCode.F1, 0x06 => KeyCode.F2, 0x04 => KeyCode.F3, 0x0C => KeyCode.F4, 0x03 => KeyCode.F5, 0x0B => KeyCode.F6,
            0x83 => KeyCode.F7, 0x0A => KeyCode.F8, 0x01 => KeyCode.F9, 0x09 => KeyCode.F10, 0x78 => KeyCode.F11, 0x07 => KeyCode.F12,
            0x77 => KeyCode.NumLock, 0x14 => KeyCode.LeftControl, 0x12 => KeyCode.LeftShift, 0x11 => KeyCode.LeftAlt,
            0x59 => KeyCode.RightShift,
            _ => KeyCode.None,
        };

        private static KeyCode ExtendedCode(byte value) => value switch
        {
            0x14 => KeyCode.RightControl, 0x11 => KeyCode.RightAlt, 0x1F => KeyCode.LeftGui, 0x27 => KeyCode.RightGui,
            0x70 => KeyCode.Insert, 0x6C => KeyCode.Home, 0x7D => KeyCode.PageUp, 0x71 => KeyCode.Delete, 0x69 => KeyCode.End,
            0x7A => KeyCode.PageDown, 0x74 => KeyCode.Right, 0x6B => KeyCode.Left, 0x72 => KeyCode.Down, 0x75 => KeyCode.Up,
            0x5A => KeyCode.Enter, 0x4A => KeyCode.Slash,
            _ => KeyCode.None,                          // E0 12 and E0 59, Print Screen's fake shifts, among them
        };
    }
}
