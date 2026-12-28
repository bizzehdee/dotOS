#nullable enable
using System;
using DotKernel.Abi;

namespace DotKernel.Drivers.Block.Nvme
{
    /// <summary>
    /// One namespace of a controller (#70), which shares its queue and memory with the others. One that was deleted is gone for good,
    /// also when there is another with its number (#72).
    /// </summary>
    internal sealed class NvmeDisk : IDisk
    {
        private readonly NvmeController _controller;
        private readonly ulong[] _identity;             // what the vendor or the controller gave it, zeros for nothing
        private volatile bool _cancelled;

        private NvmeDisk(NvmeController controller, uint space, ulong blocks, uint blockBytes, bool isReadOnly, ulong[] identity)
        {
            _identity = identity;
            _controller = controller;
            Id = space;
            Blocks = blocks;
            BlockBytes = blockBytes;
            IsReadOnly = isReadOnly;
        }

        public uint Id { get; }

        public bool IsCancelled => _cancelled;

        /// <summary>The controller said that it went; under <see cref="Gate"/>.</summary>
        public bool IsGone { get; set; }

        public ulong Blocks { get; }

        public uint BlockBytes { get; }

        public uint MaxBlocks => _controller.MaxBytes / BlockBytes;

        public bool IsReadOnly { get; }

        public Span<byte> Data => _controller.Data.Span;

        public Gate Gate => _controller.Gate;

        /// <summary>
        /// From the namespace's identify structure in <paramref name="data"/> (NVMe 1.4 figure 247); false for blocks that are not 512 to
        /// 4096 bytes, or that carry metadata or protection information.
        /// </summary>
        public static bool TryRead(NvmeController controller, uint space, DmaBuffer data, out NvmeDisk? disk)
        {
            const int formatsAt = 128;
            var blocks = data.Read32(0) | (ulong)data.Read32(4) << 32;
            var format = data.Read32(formatsAt + (data.Span[26] & 0xF) * 4);
            var metadata = format & 0xFFFF;
            var shift = (int)(format >> 16 & 0xFF);
            var isProtected = (data.Span[29] & 7) != 0;
            var isUsable = blocks != 0 && metadata == 0 && !isProtected && shift < 32 && DiskLimits.IsBlockSize(1u << shift);
            // The namespace's NGUID, and its EUI64.
            var identity = new ulong[3];
            for (var i = 0; i < 6; i++)
                identity[i / 2] |= (ulong)data.Read32(104 + i * 4) << (i % 2 * 32);
            disk = isUsable ? new NvmeDisk(controller, space, blocks, 1u << shift, (data.Span[99] & 1) != 0, identity) : null;
            return isUsable;
        }

        /// <summary>
        /// Whether <paramref name="now"/>, with the same number, is still this one. When the controller says that something changed
        /// (<paramref name="isListed"/>) only a unique identifier can tell: it may have been deleted and made again.
        /// </summary>
        public bool IsStill(NvmeDisk now, bool isListed)
        {
            var isSame = Blocks == now.Blocks && BlockBytes == now.BlockBytes && IsReadOnly == now.IsReadOnly;
            var hasIdentity = false;
            for (var i = 0; i < _identity.Length; i++)
            {
                isSame &= _identity[i] == now._identity[i];
                hasIdentity |= _identity[i] != 0;
            }

            return isSame && (hasIdentity || !isListed);
        }

        public Status Read(ulong block, uint count) => _controller.Transfer(this, block, count, count * BlockBytes, false);

        public Status Write(ulong block, uint count) => _controller.Transfer(this, block, count, count * BlockBytes, true);

        public Status Flush() => _controller.Flush(this);

        /// <summary>The controller and its other namespaces go on; it is reset first if it still had a request of this one.</summary>
        public void Cancel() => _cancelled = true;
    }
}
