#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>A packet that is being made, from its data outwards: each protocol puts its header in front.</summary>
    internal sealed class Packet
    {
        private const int Bytes = 2048;
        private const int Headroom = 128;                   // Ethernet, IPv6 and TCP with all its options

        private readonly byte[] _bytes = new byte[Bytes];
        private int _start;
        private int _end;

        public ReadOnlySpan<byte> Content => _bytes.AsSpan(_start, _end - _start);

        public int Length => _end - _start;

        public void Clear() => _start = _end = Headroom;

        /// <summary>Room for a header, with what was there before.</summary>
        public Span<byte> Prepend(int bytes)
        {
            _start -= bytes;
            return _bytes.AsSpan(_start, bytes);
        }

        public void Append(ReadOnlySpan<byte> data)
        {
            data.CopyTo(_bytes.AsSpan(_end));
            _end += data.Length;
        }
    }
}
