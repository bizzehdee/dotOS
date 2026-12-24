#nullable enable
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.StorageSubsystem
{
    /// <summary>
    /// Serves a disk's volumes as block devices (#71). The caller's badge says which volume it has, and every place it names is counted
    /// from that volume's start and checked against its end, so a session reaches nothing else of the disk.
    /// </summary>
    internal sealed class VolumeRequests : IBlockDevice
    {
        private const uint MostBytes = 128 * 1024;

        private readonly CachedDisk _disk;
        private readonly List<Volume> _volumes;

        public VolumeRequests(CachedDisk disk, List<Volume> volumes)
        {
            _disk = disk;
            _volumes = volumes;
        }

        /// <summary>The badge of sessions to the volume at <paramref name="index"/>; never 0, which is no badge.</summary>
        public static ulong BadgeFor(int index) => (ulong)index + 1;

        public Status GetGeometry(out ulong blocks, out uint blockBytes, out uint maxBlocks, out bool isReadOnly)
        {
            var volume = Caller();
            blocks = volume?.Blocks ?? 0;
            blockBytes = _disk.BlockBytes;
            maxBlocks = MostBytes / blockBytes;
            isReadOnly = volume == null || IsReadOnly(volume);
            return volume == null ? Status.MissingRights : Status.Ok;
        }

        public Status Read(ulong block, uint count, MemoryObject buffer, out MemoryObject filled) => Move(block, count, buffer, false, out filled);

        public Status Write(ulong block, uint count, MemoryObject buffer, out MemoryObject returned) => Move(block, count, buffer, true, out returned);

        public Status Flush() => Caller() == null ? Status.MissingRights : _disk.Flush();

        public Status Barrier() => Caller() == null ? Status.MissingRights : _disk.Barrier();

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

            var volume = Caller();
            status = volume == null ? Status.MissingRights : Check(volume, block, count, isWrite, pages.Length);
            if (status == Status.Ok)
                status = isWrite ? _disk.Write(volume!.FirstBlock + block, count, pages) : _disk.Read(volume!.FirstBlock + block, count, pages);
            returned = pages.Detach();
            // The reply moves it to the caller; when it cannot, it goes (as in the drivers' BlockRequests).
            IpcServer.ReleaseAfterReply(returned.Handle);
            return status;
        }

        private Status Check(Volume volume, ulong block, uint count, bool isWrite, int room)
        {
            if (count == 0 || count > MostBytes / _disk.BlockBytes || block >= volume.Blocks || count > volume.Blocks - block || (ulong)count * _disk.BlockBytes > (ulong)room)
                return Status.InvalidArgument;
            return isWrite && IsReadOnly(volume) ? Status.MissingRights : Status.Ok;
        }

        private bool IsReadOnly(Volume volume) => volume.IsReadOnly || _disk.IsReadOnly;

        private Volume? Caller()
        {
            var index = IpcServer.CallerBadge - 1;
            return index < (ulong)_volumes.Count ? _volumes[(int)index] : null;
        }
    }
}
