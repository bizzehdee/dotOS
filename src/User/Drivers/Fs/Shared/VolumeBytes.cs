#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.Drivers.Fs
{
    /// <summary>
    /// A volume as bytes (#76): its blocks behind a block device's session, any range at once. A write to part of a block reads the rest of
    /// it first. For one call at a time.
    /// </summary>
    internal sealed class VolumeBytes
    {
        private const int MostBytes = 128 * 1024;

        private readonly BlockDeviceProxy _volume;
        private readonly byte[] _edge;
        private readonly byte[] _zeros;
        private readonly int _pieceBytes;
        private MemoryObject _memory;                       // what the requests travel in; not valid when it was lost with one

        private VolumeBytes(BlockDeviceProxy volume, ulong blocks, uint blockBytes, uint maxBlocks, bool isReadOnly)
        {
            _volume = volume;
            BlockBytes = blockBytes;
            Length = blocks * blockBytes;
            IsReadOnly = isReadOnly;
            _pieceBytes = maxBlocks < MostBytes / blockBytes ? (int)(maxBlocks * blockBytes) : MostBytes;
            _edge = new byte[(int)blockBytes];
            _zeros = new byte[4096];
        }

        /// <summary>A power of 2, 512 to 4096.</summary>
        public uint BlockBytes { get; }

        public ulong Length { get; }

        public bool IsReadOnly { get; }

        /// <returns>Null, with the reason, when it does not say what it is, or that makes no sense.</returns>
        public static VolumeBytes? Open(BlockDeviceProxy volume, out Status status)
        {
            status = volume.GetGeometry(out var blocks, out var blockBytes, out var maxBlocks, out var isReadOnly);
            if (status != Status.Ok)
                return null;
            if (blockBytes is < 512 or > 4096 || (blockBytes & (blockBytes - 1)) != 0 || maxBlocks == 0 || blocks > ulong.MaxValue / blockBytes)
            {
                status = Status.InvalidArgument;
                return null;
            }

            return new VolumeBytes(volume, blocks, blockBytes, maxBlocks, isReadOnly);
        }

        /// <summary><see cref="Status.InvalidArgument"/> for a range that leaves the volume.</summary>
        public Status Read(ulong offset, Span<byte> into)
        {
            if (!IsInside(offset, into.Length))
                return Status.InvalidArgument;
            for (var done = 0; done < into.Length;)
            {
                var skip = (int)((offset + (ulong)done) % BlockBytes);
                var count = into.Length - done < _pieceBytes - skip ? into.Length - done : _pieceBytes - skip;
                var status = ReadPiece((offset + (ulong)done) / BlockBytes, skip, into.Slice(done, count));
                if (status != Status.Ok)
                    return status;
                done += count;
            }

            return Status.Ok;
        }

        /// <summary>As <see cref="IBlockDevice.Write"/>: taken, not yet on the medium.</summary>
        public Status Write(ulong offset, ReadOnlySpan<byte> from)
        {
            if (!IsInside(offset, from.Length))
                return Status.InvalidArgument;
            for (var done = 0; done < from.Length;)
            {
                var at = offset + (ulong)done;
                var skip = (int)(at % BlockBytes);
                var left = from.Length - done;
                Status status;
                int count;
                if (skip != 0 || left < (int)BlockBytes)
                {
                    count = left < (int)BlockBytes - skip ? left : (int)BlockBytes - skip;
                    status = ReadPiece(at / BlockBytes, 0, _edge);
                    if (status == Status.Ok)
                    {
                        from.Slice(done, count).CopyTo(_edge.AsSpan(skip));
                        status = WritePiece(at / BlockBytes, _edge);
                    }
                }
                else
                {
                    count = left < _pieceBytes ? left - left % (int)BlockBytes : _pieceBytes;
                    status = WritePiece(at / BlockBytes, from.Slice(done, count));
                }

                if (status != Status.Ok)
                    return status;
                done += count;
            }

            return Status.Ok;
        }

        public Status WriteZeros(ulong offset, ulong count)
        {
            while (count != 0)
            {
                var piece = count < (ulong)_zeros.Length ? (int)count : _zeros.Length;
                // The first piece ends where the others can be whole.
                var over = (int)(offset % (ulong)_zeros.Length);
                if (over != 0 && piece > _zeros.Length - over)
                    piece = _zeros.Length - over;
                var status = Write(offset, _zeros.AsSpan(0, piece));
                if (status != Status.Ok)
                    return status;
                offset += (ulong)piece;
                count -= (ulong)piece;
            }

            return Status.Ok;
        }

        /// <summary>See <see cref="IBlockDevice.Barrier"/>.</summary>
        public Status Barrier() => _volume.Barrier();

        /// <summary>See <see cref="IBlockDevice.Flush"/>.</summary>
        public Status Flush() => _volume.Flush();

        private bool IsInside(ulong offset, int count) => offset <= Length && (ulong)count <= Length - offset;

        // From `skip` bytes into the block; all of it is on the volume.
        private Status ReadPiece(ulong block, int skip, Span<byte> into)
        {
            var status = Prepare();
            if (status != Status.Ok)
                return status;
            var memory = _memory;
            status = _volume.Read(block, Blocks(skip + into.Length), memory, out var filled);
            TakeBack(memory, filled);
            var pages = status == Status.Ok ? PageBuffer.Open(_memory, out status) : null;
            if (pages == null)
                return status;
            status = pages.Read(skip, into);
            _memory = pages.Detach();
            return status;
        }

        private Status WritePiece(ulong block, ReadOnlySpan<byte> from)
        {
            var status = Prepare();
            var pages = status == Status.Ok ? PageBuffer.Open(_memory, out status) : null;
            if (pages == null)
                return status;
            status = pages.Write(0, from);
            var memory = _memory = pages.Detach();
            if (status != Status.Ok)
                return status;
            status = _volume.Write(block, Blocks(from.Length), memory, out var returned);
            TakeBack(memory, returned);
            return status;
        }

        private uint Blocks(int bytes) => ((uint)bytes + BlockBytes - 1) / BlockBytes;

        private Status Prepare()
        {
            if (_memory.IsValid)
                return Status.Ok;
            var pages = PageBuffer.Allocate((_pieceBytes + PageBuffer.PageBytes - 1) / PageBuffer.PageBytes, out var status);
            if (pages != null)
                _memory = pages.Detach();
            return status;
        }

        private void TakeBack(MemoryObject sent, MemoryObject returned)
        {
            _memory = returned;
            // It never left when nobody took it; when it was lost, closing it does nothing.
            if (!returned.IsValid)
                sent.Close();
        }
    }
}
