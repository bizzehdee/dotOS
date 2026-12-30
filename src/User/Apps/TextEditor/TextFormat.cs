using System;
using System.Text;

namespace DotOS.TextEditor
{
    /// <summary>
    /// How a file holds its text: UTF-8, with or without a mark at its beginning, and with <c>\n</c> or <c>\r\n</c> at the end of each line. What was read and not changed is
    /// written as it was, byte for byte.
    /// </summary>
    internal sealed class TextFormat
    {
        private const char ByteOrderMark = '\uFEFF';
        private const int Unknown = 0xFFFD;

        private TextFormat(bool hasMark, bool hasReturns)
        {
            HasMark = hasMark;
            HasReturns = hasReturns;
        }

        /// <summary>For a new file.</summary>
        public static TextFormat Usual { get; } = new TextFormat(false, false);

        public bool HasMark { get; }

        /// <summary>Every line ends with <c>\r\n</c>. In a file with some of each kind the <c>\r</c>s stay in the text.</summary>
        public bool HasReturns { get; }

        /// <summary>False when it is not UTF-8. Lines of <paramref name="text"/> are separated by <c>\n</c>.</summary>
        public static bool TryRead(ReadOnlySpan<byte> bytes, out string text, out TextFormat format)
        {
            text = string.Empty;
            format = Usual;
            var characters = new char[bytes.Length];        // never more than there are bytes
            var count = 0;
            var returns = 0;
            var ends = 0;
            for (var at = 0; at < bytes.Length;)
            {
                if (!TryNext(bytes, ref at, out var character))
                    return false;
                if (character >= 0x10000)
                {
                    characters[count++] = (char)(0xD800 + ((character - 0x10000) >> 10));
                    character = 0xDC00 + ((character - 0x10000) & 0x3FF);
                }

                if (character == '\n')
                {
                    ends++;
                    if (count != 0 && characters[count - 1] == '\r')
                        returns++;
                }

                characters[count++] = (char)character;
            }

            format = new TextFormat(count != 0 && characters[0] == ByteOrderMark, ends != 0 && returns == ends);
            var from = format.HasMark ? 1 : 0;
            var to = from;
            for (var i = from; i < count; i++)
            {
                if (!format.HasReturns || characters[i] != '\r' || i + 1 == count || characters[i + 1] != '\n')
                    characters[to++] = characters[i];
            }

            text = new string(new ReadOnlySpan<char>(characters).Slice(from, to - from));
            return true;
        }

        public byte[] Write(string text)
        {
            // Counted first, then written.
            var bytes = new byte[Encode(text, null)];
            Encode(text, bytes);
            return bytes;
        }

        private int Encode(string text, byte[]? into)
        {
            var count = 0;
            if (HasMark)
                Put(ByteOrderMark, into, ref count);
            for (var i = 0; i < text.Length; i++)
            {
                int character = text[i];
                if (character == '\n' && HasReturns)
                    Put('\r', into, ref count);
                if (character is >= 0xD800 and <= 0xDFFF)
                {
                    var isPair = character <= 0xDBFF && i + 1 < text.Length && text[i + 1] is >= (char)0xDC00 and <= (char)0xDFFF;
                    character = isPair ? 0x10000 + ((character - 0xD800) << 10) + (text[++i] - 0xDC00) : Unknown;
                }

                Put(character, into, ref count);
            }

            return count;
        }

        private static void Put(int character, byte[]? into, ref int count)
        {
            var more = character < 0x80 ? 0 : character < 0x800 ? 1 : character < 0x10000 ? 2 : 3;
            if (into != null)
            {
                into[count] = (byte)(more == 0 ? character : (0xF80 >> more & 0xFF) | character >> (6 * more));
                for (var i = 1; i <= more; i++)
                    into[count + i] = (byte)(0x80 | (character >> (6 * (more - i)) & 0x3F));
            }

            count += more + 1;
        }

        // RFC 3629: nothing longer than needed, no halves of pairs, and nothing beyond U+10FFFF.
        private static bool TryNext(ReadOnlySpan<byte> bytes, ref int at, out int character)
        {
            character = bytes[at++];
            if (character < 0x80)
                return true;
            var more = character is >= 0xC2 and < 0xE0 ? 1 : character is >= 0xE0 and < 0xF0 ? 2 : character is >= 0xF0 and < 0xF5 ? 3 : 0;
            if (more == 0 || at + more > bytes.Length)
                return false;
            character &= 0x3F >> more;
            for (var i = 0; i < more; i++)
            {
                var next = bytes[at++];
                if ((next & 0xC0) != 0x80)
                    return false;
                character = character << 6 | next & 0x3F;
            }

            return more == 1 || (more == 2 ? character is (>= 0x800 and < 0xD800) or > 0xDFFF : character is >= 0x10000 and <= 0x10FFFF);
        }
    }
}
