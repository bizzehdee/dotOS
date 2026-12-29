#nullable enable
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// The memory for what connections send and receive, in pieces of one size and with one limit for all. Used pieces are kept, as the heap would
    /// not give them back.
    /// </summary>
    internal sealed class ChunkPool
    {
        public const int ChunkBytes = 4096;

        private const int Most = 3072;                      // 12 MiB

        private readonly Stack<byte[]> _free = new Stack<byte[]>();
        private int _made;

        public int InUse => _made - _free.Count;

        /// <summary>Null when all are in use.</summary>
        public byte[]? Take()
        {
            if (_free.TryPop(out var chunk))
                return chunk;
            if (_made == Most)
                return null;
            _made++;
            return new byte[ChunkBytes];
        }

        public void Return(byte[] chunk) => _free.Push(chunk);
    }
}
