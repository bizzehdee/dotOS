#nullable enable

using System;

namespace DotKernel.Tls
{
    /// <summary>Bytes that go in at the end and come out at the front (#93).</summary>
    internal sealed class ByteQueue
    {
        private const int LeastBytes = 256;

        private byte[] _data = Array.Empty<byte>();
        private int _from;

        public int Count { get; private set; }

        /// <summary>All of it, until the next change.</summary>
        public Span<byte> Bytes => _data.AsSpan(_from, Count);

        public void Append(ReadOnlySpan<byte> bytes) => bytes.CopyTo(Extend(bytes.Length));

        public void AppendByte(byte value) => Extend(1)[0] = value;

        public void AppendNumber(int value, int bytes)
        {
            var to = Extend(bytes);
            for (var i = bytes - 1; i >= 0; i--, value >>= 8)
                to[i] = (byte)value;
        }

        /// <summary>Room for the length of what follows, which <see cref="EndLength"/> writes.</summary>
        public int BeginLength(int bytes)
        {
            AppendNumber(0, bytes);
            return Count;
        }

        public void EndLength(int begun, int bytes)
        {
            var length = Count - begun;
            for (var i = 1; i <= bytes; i++, length >>= 8)
                Bytes[begun - i] = (byte)length;
        }

        /// <summary>That many more, to be written; what is in them before means nothing.</summary>
        public Span<byte> Extend(int bytes)
        {
            if (_from + Count + bytes > _data.Length)
            {
                var needed = Count + bytes;
                var data = needed > _data.Length ? new byte[Math.Max(LeastBytes, Math.Max(needed, 2 * _data.Length))] : _data;
                Bytes.CopyTo(data);                         // also over itself
                if (data != _data)
                    Array.Clear(_data, 0, _data.Length);
                _data = data;
                _from = 0;
            }

            Count += bytes;
            return _data.AsSpan(_from + Count - bytes, bytes);
        }

        /// <summary>Takes back the last ones.</summary>
        public void Shorten(int bytes) => Count -= bytes;

        public void Remove(int bytes)
        {
            _from += bytes;
            Count -= bytes;
            if (Count == 0)
                _from = 0;
        }

        /// <summary>Forgets it all, what was removed included.</summary>
        public void Clear()
        {
            Array.Clear(_data, 0, _data.Length);
            _data = Array.Empty<byte>();
            _from = Count = 0;
        }
    }
}
