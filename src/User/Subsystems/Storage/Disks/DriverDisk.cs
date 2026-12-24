#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.StorageSubsystem
{
    /// <summary>
    /// A disk's driver (#70) as an <see cref="IDiskLink"/> (#71). One buffer goes to the driver with each request and comes back; if the
    /// driver ends with it, the disk is gone.
    /// </summary>
    internal sealed class DriverDisk : IDiskLink
    {
        private readonly BlockDeviceProxy _driver;
        private readonly Endpoint _session;
        private PageBuffer? _buffer;

        private DriverDisk(Endpoint session)
        {
            _session = session;
            _driver = new BlockDeviceProxy(session);
        }

        public ulong Blocks { get; private set; }

        public uint BlockBytes { get; private set; }

        public uint MaxBlocks { get; private set; }

        public bool IsReadOnly { get; private set; }

        /// <summary>Takes <paramref name="session"/> over, also when it fails.</summary>
        public static Status Open(Endpoint session, out DriverDisk? disk)
        {
            const uint mostBytes = 128 * 1024;
            disk = null;
            var opened = new DriverDisk(session);
            var status = opened._driver.GetGeometry(out var blocks, out var blockBytes, out var maxBlocks, out var isReadOnly);
            if (status == Status.Ok && (blocks == 0 || maxBlocks == 0 || blockBytes < 512 || blockBytes > BlockCache.UnitBytes || (blockBytes & (blockBytes - 1)) != 0))
                status = Status.InvalidArgument;
            if (status == Status.Ok)
            {
                opened.Blocks = blocks;
                opened.BlockBytes = blockBytes;
                opened.MaxBlocks = maxBlocks < mostBytes / blockBytes ? maxBlocks : mostBytes / blockBytes;
                opened.IsReadOnly = isReadOnly;
                opened._buffer = NewBuffer(opened, out status);
            }

            if (status == Status.Ok)
                disk = opened;
            else
                opened.Close();
            return Meaning(status);
        }

        public Status Read(ulong block, uint count) => Request(block, count, false);

        public Status Write(ulong block, uint count) => Request(block, count, true);

        public Status Flush() => Meaning(_driver.Flush());

        public Status Take(int offset, Span<byte> into) => _buffer == null ? Status.DeviceRemoved : _buffer.Read(offset, into);

        public Status Put(int offset, ReadOnlySpan<byte> from) => _buffer == null ? Status.DeviceRemoved : _buffer.Write(offset, from);

        public void Close()
        {
            _buffer?.Close();
            _buffer = null;
            _session.Close();
        }

        private static PageBuffer? NewBuffer(DriverDisk disk, out Status status) =>
            PageBuffer.Allocate((int)((disk.MaxBlocks * disk.BlockBytes + PageBuffer.PageBytes - 1) / PageBuffer.PageBytes), out status);

        private Status Request(ulong block, uint count, bool isWrite)
        {
            if (_buffer == null)
                return Status.DeviceRemoved;
            var memory = _buffer.Detach();
            _buffer = null;
            var status = isWrite ? _driver.Write(block, count, memory, out var returned) : _driver.Read(block, count, memory, out returned);
            // It never left when the driver could not pay for it.
            _buffer = PageBuffer.Open(returned.IsValid ? returned : memory, out _);
            return Meaning(status);
        }

        // A driver that ended, or whose device went, takes the disk with it.
        private static Status Meaning(Status status) => status is Status.PeerDied or Status.InvalidHandle ? Status.DeviceRemoved : status;
    }
}
