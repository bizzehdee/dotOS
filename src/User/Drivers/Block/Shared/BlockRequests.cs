#nullable enable
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.Drivers.Block
{
    /// <summary>
    /// Serves a disk as an <see cref="IBlockDevice"/> (#70): checks each request, and copies between the caller's memory and the
    /// driver's own DMA memory, so the device never learns where anyone else's memory is.
    /// </summary>
    internal sealed class BlockRequests : IBlockDevice
    {
        private readonly IDisk _disk;
        private volatile bool _stopped;

        public BlockRequests(IDisk disk) => _disk = disk;

        /// <summary>The disk is going: ends the request in progress, and once this returns no other touches the device.</summary>
        public void Stop()
        {
            _stopped = true;
            _disk.Cancel();
            _disk.Gate.Enter();
            _disk.Gate.Exit();
        }

        /// <summary>The machine is going to sleep (#109): the request in progress ends, and later ones wait for <see cref="Resume"/>.</summary>
        public void Suspend() => _disk.Gate.Enter();

        public void Resume() => _disk.Gate.Exit();

        public Status GetGeometry(out ulong blocks, out uint blockBytes, out uint maxBlocks, out bool isReadOnly)
        {
            blocks = _disk.Blocks;
            blockBytes = _disk.BlockBytes;
            maxBlocks = _disk.MaxBlocks;
            isReadOnly = _disk.IsReadOnly;
            return Status.Ok;
        }

        public Status Read(ulong block, uint count, MemoryObject buffer, out MemoryObject filled) => Move(block, count, buffer, false, out filled);

        public Status Write(ulong block, uint count, MemoryObject buffer, out MemoryObject returned) => Move(block, count, buffer, true, out returned);

        public Status Flush()
        {
            _disk.Gate.Enter();
            var status = _stopped ? Status.DeviceRemoved : _disk.IsReadOnly ? Status.Ok : _disk.Flush();
            _disk.Gate.Exit();
            return status;
        }

        public Status Barrier() => Flush();

        private Status Move(ulong block, uint count, MemoryObject buffer, bool isWrite, out MemoryObject returned)
        {
            returned = default;
            var pages = PageBuffer.Open(buffer, out var status);
            if (pages == null)
            {
                if (buffer.IsValid)
                    buffer.Close();
                return status;
            }

            status = Check(block, count, isWrite, pages.Length);
            if (status == Status.Ok)
            {
                _disk.Gate.Enter();
                status = _stopped ? Status.DeviceRemoved : Transfer(block, count, pages, isWrite);
                _disk.Gate.Exit();
            }

            returned = pages.Detach();
            // The reply moves it to the caller. When it cannot, because the caller is gone or cannot pay for it, it goes instead of
            // filling this process's table; once it has moved this closes nothing.
            IpcServer.ReleaseAfterReply(returned.Handle);
            return status;
        }

        private Status Check(ulong block, uint count, bool isWrite, int room)
        {
            if (count == 0 || count > _disk.MaxBlocks || block >= _disk.Blocks || count > _disk.Blocks - block || (ulong)count * _disk.BlockBytes > (ulong)room)
                return Status.InvalidArgument;
            return isWrite && _disk.IsReadOnly ? Status.MissingRights : Status.Ok;
        }

        private Status Transfer(ulong block, uint count, PageBuffer pages, bool isWrite)
        {
            var data = _disk.Data.Slice(0, (int)(count * _disk.BlockBytes));
            if (isWrite)
            {
                var copied = pages.Read(0, data);
                return copied == Status.Ok ? _disk.Write(block, count) : copied;
            }

            var status = _disk.Read(block, count);
            return status == Status.Ok ? pages.Write(0, data) : status;
        }
    }
}
