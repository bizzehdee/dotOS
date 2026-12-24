#nullable enable
using DotKernel.Abi;

namespace DotKernel.Drivers.Block.Nvme
{
    /// <summary>One namespace of a controller (#70), which shares its queue and memory with the others.</summary>
    internal sealed class NvmeDisk : IDisk
    {
        private readonly NvmeController _controller;
        private volatile bool _cancelled;

        private NvmeDisk(NvmeController controller, uint space, ulong blocks, uint blockBytes, bool isReadOnly)
        {
            _controller = controller;
            Id = space;
            Blocks = blocks;
            BlockBytes = blockBytes;
            IsReadOnly = isReadOnly;
        }

        public uint Id { get; }

        public bool IsCancelled => _cancelled;

        public ulong Blocks { get; }

        public uint BlockBytes { get; }

        public uint MaxBlocks => _controller.MaxBytes / BlockBytes;

        public bool IsReadOnly { get; }

        public DmaBuffer Data => _controller.Data;

        public Gate Gate => _controller.Gate;

        /// <summary>
        /// From the namespace's identify structure in <see cref="Data"/> (NVMe 1.4 figure 247); false for blocks that are not 512 to
        /// 4096 bytes, or that carry metadata or protection information.
        /// </summary>
        public static bool TryRead(NvmeController controller, uint space, out NvmeDisk? disk)
        {
            const int formatsAt = 128;
            var data = controller.Data;
            var blocks = data.Read32(0) | (ulong)data.Read32(4) << 32;
            var format = data.Read32(formatsAt + (data.Span[26] & 0xF) * 4);
            var metadata = format & 0xFFFF;
            var shift = (int)(format >> 16 & 0xFF);
            var isProtected = (data.Span[29] & 7) != 0;
            var isUsable = blocks != 0 && metadata == 0 && !isProtected && shift < 32 && DiskLimits.IsBlockSize(1u << shift);
            disk = isUsable ? new NvmeDisk(controller, space, blocks, 1u << shift, (data.Span[99] & 1) != 0) : null;
            return isUsable;
        }

        public Status Read(ulong block, uint count) => _controller.Transfer(this, block, count, count * BlockBytes, false);

        public Status Write(ulong block, uint count) => _controller.Transfer(this, block, count, count * BlockBytes, true);

        public Status Flush() => _controller.Flush(this);

        /// <summary>The controller and its other namespaces go on; it is reset first if it still had a request of this one.</summary>
        public void Cancel() => _cancelled = true;
    }
}
