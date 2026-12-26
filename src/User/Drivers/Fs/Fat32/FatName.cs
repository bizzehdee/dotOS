#nullable enable
using System;

namespace DotKernel.Drivers.Fs.Fat32
{
    /// <summary>FAT's names (#76): long ones as they are, and the short one of 8 and 3 characters that every entry has.</summary>
    internal static class FatName
    {
        /// <summary>A short name: 8 characters and 3 more, filled up with spaces, without the dot.</summary>
        public const int ShortBytes = 11;

        /// <summary>The first byte of an entry that is free; a name that begins so has 5 there instead.</summary>
        public const byte Free = 0xE5;

        private const int BaseBytes = 8;
        private const byte FreeStandIn = 5;
        private const byte LowerBase = 8;                   // NT's bits, for a name that would do without a long one but for its case
        private const byte LowerExtension = 16;

        // Code page 437 from 0x80 on.
        private const string Upper437 =
            "\u00C7\u00FC\u00E9\u00E2\u00E4\u00E0\u00E5\u00E7\u00EA\u00EB\u00E8\u00EF\u00EE\u00EC\u00C4\u00C5\u00C9\u00E6\u00C6\u00F4\u00F6\u00F2\u00FB\u00F9\u00FF\u00D6\u00DC\u00A2\u00A3\u00A5\u20A7\u0192" +
            "\u00E1\u00ED\u00F3\u00FA\u00F1\u00D1\u00AA\u00BA\u00BF\u2310\u00AC\u00BD\u00BC\u00A1\u00AB\u00BB\u2591\u2592\u2593\u2502\u2524\u2561\u2562\u2556\u2555\u2563\u2551\u2557\u255D\u255C\u255B\u2510" +
            "\u2514\u2534\u252C\u251C\u2500\u253C\u255E\u255F\u255A\u2554\u2569\u2566\u2560\u2550\u256C\u2567\u2568\u2564\u2565\u2559\u2558\u2552\u2553\u256B\u256A\u2518\u250C\u2588\u2584\u258C\u2590\u2580" +
            "\u03B1\u00DF\u0393\u03C0\u03A3\u03C3\u00B5\u03C4\u03A6\u0398\u03A9\u03B4\u221E\u03C6\u03B5\u2229\u2261\u00B1\u2265\u2264\u2320\u2321\u00F7\u2248\u00B0\u2219\u00B7\u221A\u207F\u00B2\u25A0\u00A0";

        /// <summary>Whether a file can be called that: the format's rules, which Windows shares.</summary>
        public static bool IsAllowed(string name)
        {
            if (name.Length is 0 or > 255 || name[name.Length - 1] is '.' or ' ')
                return false;
            foreach (var c in name.AsSpan())
            {
                if (!IsAllowed(c))
                    return false;
            }

            return true;
        }

        /// <summary>Whether two names are the same but for case. Not only for letters that a short name can have, so the same everywhere.</summary>
        public static bool AreSame(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
        {
            if (a.Length != b.Length)
                return false;
            for (var i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i] && Fold(a[i]) != Fold(b[i]))
                    return false;
            }

            return true;
        }

        /// <summary>The upper-case letter for Latin, Greek and Cyrillic ones; anything else is itself.</summary>
        public static char Fold(char c)
        {
            if (c < 'a')
                return c;
            if (c <= 'z')
                return (char)(c - 32);
            if (c is >= '\u00E0' and <= '\u00FE' and not '\u00F7' || c is >= '\u03B1' and <= '\u03CB' and not '\u03C2' || c is >= '\u0430' and <= '\u044F')
                return (char)(c - 32);
            if (c is >= '\u0450' and <= '\u045F')
                return (char)(c - 80);
            if (c == '\u00FF')
                return '\u0178';
            // Pairs of an upper-case letter and its lower-case one, which is odd in some rows and even in others.
            if (c is >= '\u0100' and <= '\u0137' and not '\u0130' and not '\u0131' || c is >= '\u014A' and <= '\u0177' || c is >= '\u0460' and <= '\u0481' || c is >= '\u048A' and <= '\u04BF'
                || c is >= '\u04D0' and <= '\u052F' || c is >= '\u1E00' and <= '\u1E95' || c is >= '\u1EA0' and <= '\u1EFF')
                return (char)(c & ~1);
            if (c is >= '\u0139' and <= '\u0148' || c is >= '\u0179' and <= '\u017E')
                return (c & 1) == 0 ? (char)(c - 1) : c;
            return c;
        }

        /// <summary>A short name as text.</summary>
        /// <param name="bytes">Its <see cref="ShortBytes"/>, untrusted.</param>
        /// <param name="lowerCase">The entry's byte with NT's bits for it.</param>
        /// <param name="isLabel">A volume's label: 11 characters without a dot.</param>
        /// <returns>Empty when it is no name.</returns>
        public static string FromShort(ReadOnlySpan<byte> bytes, byte lowerCase, bool isLabel = false)
        {
            Span<char> text = new char[ShortBytes + 1];
            var length = 0;
            for (var i = 0; i < ShortBytes; i++)
            {
                if (i == BaseBytes && !isLabel)
                {
                    length = TrimmedLength(text, length);
                    if (length == 0)
                        return string.Empty;
                    text[length++] = '.';
                }

                var c = FromOem(i == 0 && bytes[0] == FreeStandIn ? Free : bytes[i]);
                if ((lowerCase & (i < BaseBytes ? LowerBase : LowerExtension)) != 0)
                    c = Lower(c);
                text[length++] = c;
            }

            length = TrimmedLength(text, length);
            if (length != 0 && text[length - 1] == '.' && !isLabel)
                length--;
            var name = new string(text.Slice(0, length));
            return isLabel ? Printable(name) : IsAllowed(name) ? name : string.Empty;
        }

        /// <summary>The short name for <paramref name="name"/>, without a number to make it unique.</summary>
        /// <param name="name">An allowed name.</param>
        /// <param name="into">Gets <see cref="ShortBytes"/>.</param>
        /// <param name="isExact">It says all of the name, but for case.</param>
        /// <returns>Whether it is the very name, so that no long one is needed.</returns>
        public static bool ToShort(string name, Span<byte> into, out bool isExact)
        {
            into.Slice(0, ShortBytes).Fill((byte)' ');
            isExact = true;
            var isSame = true;
            var dot = name.Length - 1;
            while (dot >= 0 && name[dot] != '.')
                dot--;
            // A name that only begins with dots has no extension.
            var start = 0;
            while (start < name.Length && name[start] is '.' or ' ')
                start++;
            if (dot < start)
                dot = name.Length;
            isExact &= start == 0;
            var at = 0;
            for (var i = start; i < name.Length; i++)
            {
                if (i == dot)
                {
                    at = BaseBytes;
                    continue;
                }

                var c = name[i];
                if (c is ' ' or '.')
                {
                    isExact = false;
                    continue;
                }

                if (at == (i < dot ? BaseBytes : ShortBytes))
                {
                    isExact = false;
                    continue;
                }

                if (c is > '~' or '+' or ',' or ';' or '=' or '[' or ']')
                {
                    isExact = false;
                    c = '_';
                }
                else if (c is >= 'a' and <= 'z')
                {
                    isSame = false;
                    c = (char)(c - 32);
                }

                into[at++] = (byte)c;
            }

            if (into[0] == ' ')
            {
                // Nothing of its base could be kept.
                into[0] = (byte)'_';
                isExact = false;
            }

            return isExact && isSame;
        }

        /// <summary>Puts <c>~<paramref name="number"/></c> at the end of a short name's base, over what is there.</summary>
        public static void Number(Span<byte> name, uint number)
        {
            Span<byte> digits = new byte[BaseBytes];
            var count = 0;
            do
            {
                digits[count++] = (byte)('0' + number % 10);
                number /= 10;
            }
            while (number != 0);

            var at = 0;
            while (at < BaseBytes - count - 1 && name[at] != ' ')
                at++;
            name[at++] = (byte)'~';
            while (count > 0)
                name[at++] = digits[--count];
            while (at < BaseBytes)
                name[at++] = (byte)' ';
        }

        /// <summary>Two characters of a short name and four digits made from the long one: for when many begin alike.</summary>
        public static void Scatter(Span<byte> name, string longName)
        {
            uint hash = 2166136261;
            foreach (var c in longName.AsSpan())
                hash = (hash ^ c) * 16777619;
            hash ^= hash >> 16;
            var at = name[1] == ' ' ? 1 : 2;
            for (var i = 0; i < 4; i++, hash >>= 4)
                name[at++] = (byte)"0123456789ABCDEF"[(int)(hash & 15)];
            while (at < BaseBytes)
                name[at++] = (byte)' ';
        }

        /// <summary>What each part of a long name carries of the short one, to show that they belong together.</summary>
        public static byte Checksum(ReadOnlySpan<byte> shortName)
        {
            byte sum = 0;
            for (var i = 0; i < ShortBytes; i++)
                sum = (byte)((byte)(sum << 7 | sum >> 1) + shortName[i]);
            return sum;
        }

        public static bool IsAllowed(char c) => c >= ' ' && c is not ('"' or '*' or '/' or ':' or '<' or '>' or '?' or '\\' or '|' or '\u007F' or (>= '\u0080' and <= '\u009F'));

        // Of the letters in code page 437.
        private static char Lower(char c) =>
            c is >= 'A' and <= 'Z' || c is >= '\u00C0' and <= '\u00DE' and not '\u00D7' || c is >= '\u0391' and <= '\u03A9' ? (char)(c + 32) : c;

        private static char FromOem(byte b) => b < 0x80 ? (char)b : Upper437[b - 0x80];

        private static int TrimmedLength(Span<char> text, int length)
        {
            while (length > 0 && text[length - 1] == ' ')
                length--;
            return length;
        }

        private static string Printable(string text)
        {
            var characters = new char[text.Length];
            for (var i = 0; i < characters.Length; i++)
                characters[i] = text[i] is < ' ' or '\u007F' ? '?' : text[i];
            return new string(characters);
        }
    }
}
