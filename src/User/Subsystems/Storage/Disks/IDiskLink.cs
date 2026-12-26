#nullable enable
using System;
using DotKernel.Abi;

namespace DotKernel.StorageSubsystem
{
    /// <summary>
    /// A disk as the cache and the partition reader use it (#71): requests of whole blocks, through a buffer of
    /// <see cref="MaxBlocks"/> blocks that the disk's driver gets and gives back. One request at a time.
    /// </summary>
    internal interface IDiskLink
    {
        ulong Blocks { get; }

        /// <summary>A power of 2, 512 to 4096.</summary>
        uint BlockBytes { get; }

        uint MaxBlocks { get; }

        bool IsReadOnly { get; }

        /// <summary>Into the buffer, which <see cref="Take"/> reads.</summary>
        Status Read(ulong block, uint count);

        /// <summary>From the buffer, which <see cref="Put"/> fills.</summary>
        Status Write(ulong block, uint count);

        /// <summary>Everything written so far is on the medium.</summary>
        Status Flush();

        Status Take(int offset, Span<byte> into);

        Status Put(int offset, ReadOnlySpan<byte> from);

        void Close();
    }
}
