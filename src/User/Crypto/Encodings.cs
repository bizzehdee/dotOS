#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>Lower-case hexadecimal and Base64 (RFC 4648 section 4, with padding), for signature records (#51).</summary>
    public static class Encodings
    {
        private const string HexDigits = "0123456789abcdef";

        public static string ToHex(ReadOnlySpan<byte> bytes)
        {
            var text = new char[2 * bytes.Length];
            for (var i = 0; i < bytes.Length; i++)
            {
                text[2 * i] = HexDigits[bytes[i] >> 4];
                text[2 * i + 1] = HexDigits[bytes[i] & 0xF];
            }

            return new string(text);
        }

        /// <summary>Decodes Base64 with padding; null for any other character, a bad length or bad padding.</summary>
        public static byte[]? FromBase64(string text)
        {
            if (text.Length % 4 != 0)
                return null;
            var padding = text.Length > 0 && text[text.Length - 1] == '=' ? text.Length > 1 && text[text.Length - 2] == '=' ? 2 : 1 : 0;
            var bytes = new byte[text.Length / 4 * 3 - padding];
            var at = 0;
            for (var i = 0; i < text.Length; i += 4)
            {
                var quad = 0;
                for (var j = 0; j < 4; j++)
                {
                    var c = text[i + j];
                    var last = i + 4 == text.Length;
                    int value;
                    if (c == '=' && last && j >= 4 - padding)
                        value = 0;
                    else if ((value = Sextet(c)) < 0)
                        return null;
                    quad = quad << 6 | value;
                }

                for (var k = 0; k < 3 && at < bytes.Length; k++)
                    bytes[at++] = (byte)(quad >> (16 - 8 * k));
            }

            return bytes;
        }

        private static int Sextet(char c) => c switch
        {
            >= 'A' and <= 'Z' => c - 'A',
            >= 'a' and <= 'z' => c - 'a' + 26,
            >= '0' and <= '9' => c - '0' + 52,
            '+' => 62,
            '/' => 63,
            _ => -1,
        };
    }
}
