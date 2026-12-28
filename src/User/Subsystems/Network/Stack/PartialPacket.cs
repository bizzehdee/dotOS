#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>A packet of which not all fragments are here.</summary>
    internal sealed class PartialPacket
    {
        private const int MostHeader = 60;
        private const int MostData = 65535;
        private const int MostFragments = 64;
        private const ulong LifeNanoseconds = 60 * StackState.Second;

        private readonly byte[] _bytes = new byte[MostHeader + MostData];       // the header ends where the data begins
        private readonly int[] _starts = new int[MostFragments];
        private readonly int[] _ends = new int[MostFragments];
        private int _count;
        private int _headerBytes;
        private int _received;
        private int _total;                                 // -1 until the last fragment is here
        private bool _isBad;

        public FragmentKey Key { get; private set; }

        /// <summary><see cref="Datagram.IsToMany"/>.</summary>
        public bool IsToMany { get; private set; }

        public ulong Deadline { get; private set; }

        public bool IsWhole => !_isBad && _received == _total;

        /// <summary>A whole one, behind the header of its first fragment.</summary>
        public ReadOnlySpan<byte> Packet => _bytes.AsSpan(MostHeader - _headerBytes, _headerBytes + _total);

        /// <summary>Of a whole one.</summary>
        public ReadOnlySpan<byte> Data => _bytes.AsSpan(MostHeader, _total);

        /// <summary>The first fragment; empty when it is not here.</summary>
        public ReadOnlySpan<byte> First
        {
            get
            {
                for (var i = 0; i < _count; i++)
                {
                    if (_starts[i] == 0)
                        return _bytes.AsSpan(MostHeader - _headerBytes, _headerBytes + _ends[i]);
                }

                return default;
            }
        }

        public void Begin(in FragmentKey key, bool isToMany, ulong now)
        {
            IsToMany = isToMany;
            Key = key;
            Deadline = now + LifeNanoseconds;
            _count = _headerBytes = _received = 0;
            _total = -1;
            _isBad = false;
        }

        public void Add(ReadOnlySpan<byte> header, ReadOnlySpan<byte> data, int offset, bool isLast)
        {
            if (_isBad)
                return;
            var end = offset + data.Length;
            for (var i = 0; i < _count; i++)
            {
                if (_starts[i] == offset && _ends[i] == end && isLast == (end == _total))
                    return;
                if (offset < _ends[i] && end > _starts[i])
                {
                    _isBad = true;
                    return;
                }
            }

            // Nothing may be behind the last one, and there is only one last one.
            if (data.Length == 0 || end > MostData - header.Length || _count == MostFragments || (_total >= 0 && (isLast || end > _total)) || (isLast && HasBehind(end)))
            {
                _isBad = true;
                return;
            }

            data.CopyTo(_bytes.AsSpan(MostHeader + offset));
            _starts[_count] = offset;
            _ends[_count++] = end;
            _received += data.Length;
            if (isLast)
                _total = end;
            if (offset != 0)
                return;
            _headerBytes = header.Length;
            header.CopyTo(_bytes.AsSpan(MostHeader - _headerBytes));
        }

        private bool HasBehind(int end)
        {
            for (var i = 0; i < _count; i++)
            {
                if (_ends[i] > end)
                    return true;
            }

            return false;
        }
    }
}
