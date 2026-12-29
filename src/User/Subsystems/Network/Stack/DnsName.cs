#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>Names of machines (RFC 1035 §2.3.4, §4.1.4): here in small letters, without a dot at the end.</summary>
    internal static class DnsName
    {
        /// <summary>The most that a name takes in a message.</summary>
        public const int MostBytes = 255;

        private const int MostCharacters = 253;
        private const int MostInLabel = 63;
        private const int Pointer = 0xC0;

        /// <summary>Whether a program may ask for it: letters, digits, hyphens and underscores between dots, and no address.</summary>
        public static bool TryNormalize(string text, out string name)
        {
            name = string.Empty;
            var length = text.Length;
            if (length != 0 && text[length - 1] == '.')
                length--;
            if (length is 0 or > MostCharacters)
                return false;
            var characters = new char[length];
            var inLabel = 0;
            var hasLetter = false;                          // in the last label: with digits alone it would be an address
            for (var i = 0; i < length; i++)
            {
                var character = ToLower(text[i]);
                if (character == '.')
                {
                    if (inLabel == 0)
                        return false;
                    inLabel = 0;
                    hasLetter = false;
                }
                else if (!IsAllowed(character) || ++inLabel > MostInLabel)
                {
                    return false;
                }
                else
                {
                    hasLetter |= character is < '0' or > '9';
                }

                characters[i] = character;
            }

            if (inLabel == 0 || !hasLetter)
                return false;
            name = new string(characters);
            return true;
        }

        /// <summary>This machine's own (RFC 6761 §6.3).</summary>
        public static bool IsLocal(string name) => IsUnder(name, "localhost");

        /// <summary>What no server is to hear of: it knows nothing of them, and whoever listens would learn what somebody here looks for.</summary>
        public static bool IsPrivate(string name) => IsUnder(name, "local") || IsUnder(name, "invalid") || IsUnder(name, "onion");

        /// <param name="name">A normal one.</param>
        /// <returns>How many bytes it took.</returns>
        public static int Write(Span<byte> to, string name)
        {
            var lengthAt = 0;
            for (var i = 0; i < name.Length; i++)
            {
                if (name[i] != '.')
                {
                    to[i + 1] = (byte)name[i];
                    continue;
                }

                to[lengthAt] = (byte)(i - lengthAt);
                lengthAt = i + 1;
            }

            to[lengthAt] = (byte)(name.Length - lengthAt);
            to[name.Length + 1] = 0;
            return name.Length + 2;
        }

        /// <summary>Reads a name in a message, and moves behind it.</summary>
        /// <param name="name">Null when it has other characters than a program may ask for.</param>
        /// <returns>False when it is damaged.</returns>
        public static bool TryRead(ReadOnlySpan<byte> message, ref int at, out string? name)
        {
            name = null;
            var characters = new char[MostCharacters];
            var length = 0;
            var isAllowed = true;
            var position = at;
            // Each pointer leads further back than the last, so there is an end.
            var before = at;
            var hasJumped = false;
            while (true)
            {
                if (position >= message.Length)
                    return false;
                int count = message[position++];
                if ((count & Pointer) == Pointer)
                {
                    if (position == message.Length)
                        return false;
                    var target = ((count & ~Pointer) << 8) | message[position++];
                    if (!hasJumped)
                        at = position;
                    hasJumped = true;
                    if (target >= before)
                        return false;
                    before = position = target;
                    continue;
                }

                if (count == 0)
                    break;
                var dot = length == 0 ? 0 : 1;
                if (count > MostInLabel || count > message.Length - position || length + dot + count > MostCharacters)
                    return false;
                if (dot != 0)
                    characters[length++] = '.';
                for (var i = 0; i < count; i++)
                {
                    var character = ToLower((char)message[position++]);
                    isAllowed &= IsAllowed(character);
                    characters[length++] = character;
                }
            }

            if (!hasJumped)
                at = position;
            if (isAllowed)
                name = new string(characters, 0, length);
            return true;
        }

        private static bool IsUnder(string name, string end) =>
            name == end || (name.Length > end.Length && name[name.Length - end.Length - 1] == '.' && name.EndsWith(end, StringComparison.Ordinal));

        private static bool IsAllowed(char character) => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_';

        private static char ToLower(char character) => character is >= 'A' and <= 'Z' ? (char)(character + ('a' - 'A')) : character;
    }
}
