#nullable enable

using System;

namespace DotKernel.Tls
{
    /// <summary>Reads what a server sends in the handshake (RFC 8446 §3, #93). After a false nothing it gave is of use.</summary>
    internal struct WireReader
    {
        private readonly byte[] _data;
        private readonly int _end;
        private int _at;

        public WireReader(byte[] data, int from) : this(data, from, data.Length)
        {
        }

        private WireReader(byte[] data, int at, int end)
        {
            _data = data;
            _at = at;
            _end = end;
        }

        public bool IsAtEnd => _at == _end;

        public ReadOnlySpan<byte> Bytes => new ReadOnlySpan<byte>(_data).Slice(_at, _end - _at);

        public bool TryReadNumber(int bytes, out int number)
        {
            number = 0;
            if (_end - _at < bytes)
                return false;
            for (var i = 0; i < bytes; i++)
                number = (number << 8) | _data[_at++];
            return true;
        }

        public bool TryRead(int bytes, out WireReader contents)
        {
            contents = default;
            if (_end - _at < bytes)
                return false;
            contents = new WireReader(_data, _at, _at + bytes);
            _at += bytes;
            return true;
        }

        /// <summary>What has its length before it.</summary>
        public bool TryReadVector(int lengthBytes, out WireReader contents)
        {
            contents = default;
            return TryReadNumber(lengthBytes, out var length) && TryRead(length, out contents);
        }
    }
}
