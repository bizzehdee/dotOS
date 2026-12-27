#nullable enable
using System;

namespace DotKernel.Subsystems
{
    /// <summary>Text for a file (#78), one byte for each character.</summary>
    internal sealed class ByteText
    {
        private byte[] _bytes = new byte[256];

        public int Length { get; private set; }

        public ReadOnlySpan<byte> Bytes => new ReadOnlySpan<byte>(_bytes).Slice(0, Length);

        public byte[] ToArray()
        {
            var all = new byte[Length];
            Bytes.CopyTo(all);
            return all;
        }

        /// <summary>
        /// Adds <paramref name="text"/> such that it stays on its line and nothing in it can pass for something else: <c>\n</c>, <c>\r</c> and
        /// <c>\\</c> for those three, and <c>?</c> for any other control character and all that is not ASCII.
        /// </summary>
        public ByteText Add(string text)
        {
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c is '\n' or '\r' or '\\')
                {
                    Add((byte)'\\');
                    Add((byte)(c == '\n' ? 'n' : c == '\r' ? 'r' : '\\'));
                }
                else
                {
                    Add(c is >= ' ' and <= '~' ? (byte)c : (byte)'?');
                }
            }

            return this;
        }

        public ByteText EndLine()
        {
            Add((byte)'\n');
            return this;
        }

        /// <summary>Adds lines that another <see cref="ByteText"/> made, as they are.</summary>
        public ByteText AddMade(ReadOnlySpan<byte> lines)
        {
            foreach (var value in lines)
                Add(value);
            return this;
        }

        /// <summary>The characters of <paramref name="bytes"/>, as they are.</summary>
        public static string Read(ReadOnlySpan<byte> bytes)
        {
            var text = new char[bytes.Length];
            for (var i = 0; i < text.Length; i++)
                text[i] = (char)bytes[i];
            return new string(text, 0, text.Length);
        }

        private void Add(byte value)
        {
            if (Length == _bytes.Length)
            {
                var larger = new byte[_bytes.Length * 2];
                Bytes.CopyTo(larger);
                _bytes = larger;
            }

            _bytes[Length++] = value;
        }
    }
}
