using DotKernel.Interfaces;

namespace DotKernel.InputSubsystem
{
    /// <summary>
    /// What character a key gives (#56): US and UK layouts, against HID usage ids. Letters follow Shift exclusive-or Caps
    /// Lock; Control with a letter gives its control character (1 to 26); Alt and Gui give none. On UK, AltGr with 4 gives €.
    /// </summary>
    internal static class Keymaps
    {
        public const string Us = "us";
        public const string Uk = "uk";

        public static bool IsKnown(string name) => name == Us || name == Uk;

        /// <summary>The character, or 0 when the key gives none.</summary>
        public static char Character(string keymap, KeyCode code, Modifiers modifiers)
        {
            if ((modifiers & (Modifiers.Alt | Modifiers.Gui)) != 0)
                return '\0';
            var shift = (modifiers & Modifiers.Shift) != 0;
            if (code >= KeyCode.A && code <= KeyCode.Z)
            {
                var letter = (char)('a' + (code - KeyCode.A));
                if ((modifiers & Modifiers.Control) != 0)
                    return (char)(letter - 'a' + 1);
                return shift ^ ((modifiers & Modifiers.CapsLock) != 0) ? (char)(letter - 'a' + 'A') : letter;
            }

            if ((modifiers & Modifiers.Control) != 0)
                return '\0';
            var uk = keymap == Uk;
            if (uk && (modifiers & Modifiers.AltGr) != 0)
                return code == KeyCode.D4 ? '€' : '\0';
            if ((modifiers & Modifiers.AltGr) != 0)
                return '\0';
            return code switch
            {
                >= KeyCode.D1 and <= KeyCode.D9 => shift ? ShiftedDigit(uk, code - KeyCode.D1) : (char)('1' + (code - KeyCode.D1)),
                KeyCode.D0 => shift ? ')' : '0',
                KeyCode.Enter => '\n',
                KeyCode.Backspace => '\b',
                KeyCode.Tab => '\t',
                KeyCode.Space => ' ',
                KeyCode.Minus => shift ? '_' : '-',
                KeyCode.Equal => shift ? '+' : '=',
                KeyCode.LeftBracket => shift ? '{' : '[',
                KeyCode.RightBracket => shift ? '}' : ']',
                KeyCode.Backslash => uk ? (shift ? '~' : '#') : (shift ? '|' : '\\'),
                KeyCode.NonUsHash => shift ? '~' : '#',
                KeyCode.Semicolon => shift ? ':' : ';',
                KeyCode.Apostrophe => uk ? (shift ? '@' : '\'') : (shift ? '"' : '\''),
                KeyCode.Grave => uk ? (shift ? '¬' : '`') : (shift ? '~' : '`'),
                KeyCode.Comma => shift ? '<' : ',',
                KeyCode.Period => shift ? '>' : '.',
                KeyCode.Slash => shift ? '?' : '/',
                KeyCode.NonUsBackslash => shift ? '|' : '\\',
                _ => '\0',
            };
        }

        // Shift with 1 to 9: US !@#$%^&*(, UK !"£$%^&*(.
        private static char ShiftedDigit(bool uk, int index) => index switch
        {
            1 => uk ? '"' : '@',
            2 => uk ? '£' : '#',
            _ => "!@#$%^&*("[index],
        };
    }
}
