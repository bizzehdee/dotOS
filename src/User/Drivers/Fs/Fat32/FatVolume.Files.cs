#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.Drivers.Fs.Fat32
{
    // What files contain, and the clusters they have (#76).
    internal sealed partial class FatVolume
    {
        public Status Read(ulong node, ulong offset, uint count, MemoryObject buffer, out MemoryObject filled, out uint read)
        {
            read = 0;
            var pages = OpenBuffer(node, count, buffer, out filled, out var file, out var status);
            if (pages == null)
                return status;
            var left = offset >= file!.Length ? 0 : file.Length - offset < count ? (uint)(file.Length - offset) : count;
            uint done = 0;
            while (status == Status.Ok && done < left)
            {
                var piece = left - done < ScratchBytes ? left - done : ScratchBytes;
                status = FindBytes(file, offset + done, piece, out var at, out var here);
                if (status == Status.Ok)
                    status = _volume.Read(at, _scratch.AsSpan(0, (int)here));
                if (status == Status.Ok)
                    status = pages.Write((int)done, _scratch.AsSpan(0, (int)here));
                done += here;
            }

            read = status == Status.Ok ? left : 0;
            filled = GiveBack(pages);
            return status;
        }

        public Status Write(ulong node, ulong offset, uint count, MemoryObject buffer, ulong time, out MemoryObject returned, out ulong writtenAt)
        {
            writtenAt = 0;
            var pages = OpenBuffer(node, count, buffer, out returned, out var file, out var status);
            if (pages == null)
                return status;
            status = CanChange(file!);
            if (status == Status.Ok)
            {
                writtenAt = offset == IFileSystemDriver.AtEnd ? file!.Length : offset;
                status = count == 0 ? Status.Ok : Write(file!, writtenAt, count, pages, time);
            }

            returned = GiveBack(pages);
            return status;
        }

        public Status SetLength(ulong node, ulong length, ulong time)
        {
            if (!_nodes.TryGetValue(node, out var file))
                return Status.InvalidArgument;
            if (file.IsDirectory)
                return Status.WrongType;
            var status = CanChange(file);
            if (status != Status.Ok)
                return status;
            if (length > MostLength)
                return Status.NoSpace;
            if (length > file.Length)
                return Extend(file, (uint)length, time);
            return Shorten(file, (uint)length, time);
        }

        private static MemoryObject GiveBack(PageBuffer pages)
        {
            var memory = pages.Detach();
            IpcServer.ReleaseAfterReply(memory.Handle);
            return memory;
        }

        private PageBuffer? OpenBuffer(ulong node, uint count, MemoryObject buffer, out MemoryObject returned, out FatNode? file, out Status status)
        {
            returned = default;
            file = null;
            var pages = PageBuffer.Open(buffer, out status);
            if (pages == null)
            {
                if (buffer.IsValid)
                    buffer.Close();
                return null;
            }

            status = !_nodes.TryGetValue(node, out file) || count > MaxRequestBytes || count > (uint)pages.Length ? Status.InvalidArgument
                : file.IsDirectory ? Status.WrongType : Status.Ok;
            if (status == Status.Ok)
                return pages;
            returned = GiveBack(pages);
            return null;
        }

        // Before each change: whether there may be one, and room for it in memory.
        private Status CanChange(FatNode? file = null)
        {
            if (IsReadOnly || file != null && file.IsProtected)
                return Status.MissingRights;
            return HandOnIfMany();
        }

        private Status HandOnIfMany() =>
            _table.Changes > MostTableChanges || Directories.ChangedUnits > MostDirectoryChanges ? WriteBack() : Status.Ok;

        private Status Write(FatNode file, ulong offset, uint count, PageBuffer pages, ulong time)
        {
            if (offset > MostLength || count > MostLength - offset)
                return Status.NoSpace;
            var end = (uint)offset + count;
            var before = file.Length;
            var modified = file.Modified;
            // What is skipped is not what the clusters had in them before.
            var status = offset > before ? Extend(file, (uint)offset, time) : Status.Ok;
            if (status != Status.Ok)
                return status;
            if (end > file.Length)
                status = GiveClusters(file, ClustersFor(end));
            for (uint done = 0; status == Status.Ok && done < count;)
            {
                var piece = count - done < ScratchBytes ? count - done : ScratchBytes;
                status = FindBytes(file, offset + done, piece, out var at, out var here);
                if (status == Status.Ok)
                    status = pages.Read((int)done, _scratch.AsSpan(0, (int)here));
                if (status == Status.Ok)
                    status = _volume.Write(at, _scratch.AsSpan(0, (int)here));
                done += here;
            }

            if (status != Status.Ok)
            {
                if (file.Length != before)
                    Shorten(file, before, modified);
                else
                    Trim(file, ClustersFor(before));
                return status;
            }

            if (end > file.Length)
                file.Length = end;
            return WriteEntry(file, time);
        }

        // Longer, with zeros.
        private Status Extend(FatNode file, uint length, ulong time)
        {
            var before = file.Length;
            var status = GiveClusters(file, ClustersFor(length));
            for (ulong at = before; status == Status.Ok && at < length;)
            {
                var piece = length - at < int.MaxValue ? (uint)(length - at) : int.MaxValue;
                status = FindBytes(file, at, piece, out var place, out var here);
                if (status == Status.Ok)
                    status = _volume.WriteZeros(place, here);
                at += here;
            }

            if (status != Status.Ok)
            {
                Trim(file, ClustersFor(before));
                return status;
            }

            file.Length = length;
            return WriteEntry(file, time);
        }

        private Status Shorten(FatNode file, uint length, ulong time)
        {
            file.Length = length;
            var clusters = ClustersFor(length);
            if (clusters != 0)
            {
                var written = WriteEntry(file, time);
                return written == Status.Ok ? Trim(file, clusters) : written;
            }

            // Its entry must not name a cluster that is about to be free.
            var first = file.FirstCluster;
            file.Cut(0);
            var status = WriteEntry(file, time);
            return status == Status.Ok ? FreeFrom(first) : status;
        }

        private uint ClustersFor(uint length) => length == 0 ? 0 : (length - 1) / _geometry.ClusterBytes + 1;

        // Has the chain go on to `clusters` of them. What is in the new ones is somebody else's.
        private Status GiveClusters(FatNode node, uint clusters)
        {
            if (clusters == 0)
                return Status.Ok;
            var status = Follow(node, clusters - 1, out var last, out var reached);
            if (status != Status.NotFound)
                return status;
            var has = last == 0 ? 0 : reached + 1;
            status = CheckRoom(clusters - has);
            if (status == Status.Ok && last != 0 && _table.IsCut(last))
                status = WriteBack();                       // or the chain on the volume would go from its old part to a new one
            while (status == Status.Ok && has < clusters)
            {
                var wanted = clusters - has < MostTableChanges ? clusters - has : MostTableChanges;
                status = _table.Take(last, wanted, out var first, out var taken, out var isLater);
                if (status == Status.NoSpace && isLater)
                {
                    // Some were freed, and can be had once that is written.
                    status = WriteBack();
                    if (status == Status.Ok)
                        status = _table.Take(last, wanted, out first, out taken, out _);
                }

                if (status == Status.Ok && last != 0)
                    status = _table.Link(last, first);
                if (status != Status.Ok)
                    break;
                for (uint i = 0; i < taken; i++)
                    node.Learn(has++, first + i);
                last = first + taken - 1;
                status = HandOnIfMany();
            }

            return status;
        }

        // Rather than filling the volume up first. The count may be somebody's mistake.
        private Status CheckRoom(uint clusters)
        {
            if (clusters <= _table.FreeClusters)
                return Status.Ok;
            if (_table.IsCounted)
                return Status.NoSpace;
            var status = WriteBack();
            if (status == Status.Ok)
                status = _table.Count();
            return status != Status.Ok || clusters <= _table.FreeClusters ? status : Status.NoSpace;
        }

        // Leaves a chain its first `clusters`. Its entry says so already where that matters.
        private Status Trim(FatNode node, uint clusters)
        {
            if (clusters == 0)
            {
                var first = node.FirstCluster;
                node.Cut(0);
                return first == 0 ? Status.Ok : FreeFrom(first);
            }

            var status = Follow(node, clusters - 1, out var last, out _);
            uint next = 0;
            if (status == Status.Ok)
                status = _table.Follow(last, out next);
            if (status == Status.InvalidArgument)
                return Damage("a chain of clusters that leads nowhere");
            if (status == Status.NotFound || next == 0)
                return status == Status.NotFound ? Status.Ok : status;
            status = _table.Link(last, FatTable.End);
            node.Cut(clusters);
            return status == Status.Ok ? FreeFrom(next) : status;
        }

        private Status FreeFrom(uint cluster)
        {
            while (cluster != 0 && !_isDamaged)
            {
                // A loop comes to a cluster that is free already.
                var status = _table.Free(cluster, out cluster);
                if (status == Status.InvalidArgument)
                    return Damage("a chain of clusters that leads nowhere");
                if (status == Status.Ok)
                    status = HandOnIfMany();
                if (status != Status.Ok)
                    return status;
            }

            return Status.Ok;
        }
    }
}
