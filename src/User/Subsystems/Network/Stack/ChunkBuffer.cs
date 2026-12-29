#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// A window onto a stream of bytes, in chunks that it takes only when there is something to put in. Places are counted from the start of the
    /// stream. It does not know which bytes were written: its owner does, and reads only those.
    /// </summary>
    internal sealed class ChunkBuffer
    {
        private const int ChunkBytes = ChunkPool.ChunkBytes;

        private readonly ChunkPool _pool;
        private readonly byte[]?[] _chunks;
        private long _start;
        private long _end;

        /// <param name="capacity">The most between the first byte that is kept and the end of the last.</param>
        public ChunkBuffer(ChunkPool pool, int capacity)
        {
            _pool = pool;
            _chunks = new byte[]?[(capacity / ChunkBytes) + 1];
        }

        /// <summary>False when there is no memory; then some of it may have been written.</summary>
        public bool TryWrite(long at, ReadOnlySpan<byte> data)
        {
            while (data.Length != 0)
            {
                ref var chunk = ref _chunks[IndexOf(at)];
                chunk ??= _pool.Take();
                if (chunk == null)
                    return false;
                var within = (int)(at % ChunkBytes);
                var length = Math.Min(data.Length, ChunkBytes - within);
                data.Slice(0, length).CopyTo(chunk.AsSpan(within));
                data = data.Slice(length);
                at += length;
                if (at > _end)
                    _end = at;
            }

            return true;
        }

        public void Read(long at, Span<byte> into)
        {
            while (into.Length != 0)
            {
                var within = (int)(at % ChunkBytes);
                var length = Math.Min(into.Length, ChunkBytes - within);
                _chunks[IndexOf(at)]!.AsSpan(within, length).CopyTo(into);
                into = into.Slice(length);
                at += length;
            }
        }

        /// <summary>What is before <paramref name="until"/> is not needed any more.</summary>
        public void Release(long until)
        {
            // With nothing left, the last chunk goes too: many connections are idle.
            var last = until >= _end ? _end + ChunkBytes - 1 : until;
            for (var at = _start / ChunkBytes * ChunkBytes; at + ChunkBytes <= last; at += ChunkBytes)
                ReturnChunk(IndexOf(at));
            if (until > _start)
                _start = until;
        }

        public void Clear()
        {
            for (var i = 0; i < _chunks.Length; i++)
                ReturnChunk(i);
        }

        private int IndexOf(long at) => (int)(at / ChunkBytes % _chunks.Length);

        private void ReturnChunk(int index)
        {
            if (_chunks[index] is not { } chunk)
                return;
            _chunks[index] = null;
            _pool.Return(chunk);
        }
    }
}
