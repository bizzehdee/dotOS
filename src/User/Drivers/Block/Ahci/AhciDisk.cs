#nullable enable
using System;
using DotKernel.Abi;

namespace DotKernel.Drivers.Block.Ahci
{
    /// <summary>
    /// The ATA disk that was found on a port (#70). Another one on the same port, or the same one back again, is another object (#72):
    /// its clients' blocks are not this one's.
    /// </summary>
    internal sealed class AhciDisk : IDisk
    {
        private readonly AhciPort _port;
        private volatile bool _cancelled;

        public AhciDisk(AhciPort port, byte[] identity, ulong blocks, uint blockBytes)
        {
            _port = port;
            Identity = identity;
            Blocks = blocks;
            BlockBytes = blockBytes;
        }

        /// <summary>What it answered to IDENTIFY DEVICE when it was found.</summary>
        public byte[] Identity { get; }

        public bool IsCancelled => _cancelled;

        public ulong Blocks { get; }

        public uint BlockBytes { get; }

        public uint MaxBlocks => (uint)AhciPort.DataMemoryBytes / BlockBytes;

        public bool IsReadOnly => false;

        public Span<byte> Data => _port.Data.Span;

        public Gate Gate => _port.Gate;

        public Status Read(ulong block, uint count) => _port.Read(this, block, count);

        public Status Write(ulong block, uint count) => _port.Write(this, block, count);

        public Status Flush() => _port.Flush(this);

        public void Cancel() => _cancelled = true;
    }
}
