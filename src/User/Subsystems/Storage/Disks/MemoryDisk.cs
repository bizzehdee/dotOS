#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.StorageSubsystem
{
    /// <summary>Memory as a disk that cannot be written (#76): the initrd.</summary>
    internal sealed class MemoryDisk : IDiskLink
    {
        private const int MostBytes = 64 * 1024;

        private readonly PageBuffer _memory;
        private readonly byte[] _buffer = new byte[MostBytes];

        /// <param name="memory">Its blocks, which are this one's from now on.</param>
        public MemoryDisk(PageBuffer memory) => _memory = memory;

        public ulong Blocks => (ulong)_memory.Length / BlockBytes;

        public uint BlockBytes => 512;

        public uint MaxBlocks => MostBytes / BlockBytes;

        public bool IsReadOnly => true;

        public Status Read(ulong block, uint count) => block >= Blocks || count > Blocks - block || count > MaxBlocks ? Status.InvalidArgument
            : _memory.Read((int)(block * BlockBytes), _buffer.AsSpan(0, (int)(count * BlockBytes)));

        public Status Write(ulong block, uint count) => Status.MissingRights;

        public Status Flush() => Status.Ok;

        public Status Take(int offset, Span<byte> into)
        {
            _buffer.AsSpan(offset, into.Length).CopyTo(into);
            return Status.Ok;
        }

        public Status Put(int offset, ReadOnlySpan<byte> from) => Status.MissingRights;

        public void Close() => _memory.Close();
    }
}
