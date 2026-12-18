using System;

namespace DotKernel.Ipc
{
    /// <summary>
    /// The wire format of generated IPC interfaces (#46): a call's label is its interface's 16-bit protocol and its method's
    /// 16-bit id; arguments are one stream of words (the first 4 in registers, the rest in the IPC buffer), a string its
    /// length then its UTF-16 units 4 to a word, bytes their length then 8 to a word. A reply's label is the method's status.
    /// Pure: compiled into the user runtime and into tests/Host.
    /// </summary>
    public static class IpcWire
    {
        public const int RegisterWords = 4;
        public const int MaxWords = 132;
        public const int MaxCapabilities = 4;

        public static ulong Label(ushort protocol, ushort method) => ((ulong)protocol << 16) | method;

        public static ushort Protocol(ulong label) => (ushort)(label >> 16);

        public static ushort Method(ulong label) => (ushort)label;

        /// <summary>The words a string of <paramref name="chars"/> characters takes, its length included.</summary>
        public static int StringWords(int chars) => 1 + (chars + 3) / 4;

        /// <summary>The words <paramref name="bytes"/> bytes take, their length included.</summary>
        public static int ByteWords(int bytes) => 1 + (bytes + 7) / 8;

        public static void PackChars(ReadOnlySpan<char> text, Span<ulong> words)
        {
            for (var w = 0; w < (text.Length + 3) / 4; w++)
            {
                ulong word = 0;
                for (var i = 0; i < 4 && w * 4 + i < text.Length; i++)
                    word |= (ulong)text[w * 4 + i] << (16 * i);
                words[w] = word;
            }
        }

        public static void UnpackChars(ReadOnlySpan<ulong> words, Span<char> text)
        {
            for (var i = 0; i < text.Length; i++)
                text[i] = (char)(words[i / 4] >> (16 * (i % 4)));
        }

        public static void PackBytes(ReadOnlySpan<byte> bytes, Span<ulong> words)
        {
            for (var w = 0; w < (bytes.Length + 7) / 8; w++)
            {
                ulong word = 0;
                for (var i = 0; i < 8 && w * 8 + i < bytes.Length; i++)
                    word |= (ulong)bytes[w * 8 + i] << (8 * i);
                words[w] = word;
            }
        }

        public static void UnpackBytes(ReadOnlySpan<ulong> words, Span<byte> bytes)
        {
            for (var i = 0; i < bytes.Length; i++)
                bytes[i] = (byte)(words[i / 8] >> (8 * (i % 8)));
        }
    }
}
