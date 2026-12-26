#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.Drivers.Fs.Fat32
{
    /// <summary>
    /// A FAT32 volume (#76, plan §11), for one call at a time. What files contain goes to the volume at once. What is said about them, in
    /// directories and in the FAT, changes in memory and goes there in groups (<see cref="WriteBack"/>), in an order that leaves it usable
    /// whenever the power fails: at worst clusters are lost. Everything on it is untrusted; once something proves to be wrong, the volume
    /// is read-only.
    /// </summary>
    internal sealed partial class FatVolume : IServedVolume
    {
        private const uint MaxRequestBytes = 128 * 1024;
        private const int ScratchBytes = 64 * 1024;
        private const int DirectoryUnits = 64;
        private const uint MostLength = uint.MaxValue;

        // Past these, changes are handed on before more are made.
        private const int MostTableChanges = 2048;
        private const int MostDirectoryChanges = 48;

        private const uint InfoFirst = 0x4161_5252;
        private const uint InfoSecond = 0x6141_7272;
        private const int InfoSecondAt = 484;
        private const int InfoFreeAt = 488;
        private const int InfoNextAt = 492;

        private readonly VolumeBytes _volume;
        private readonly FatGeometry _geometry;
        private readonly FatTable _table;
        private readonly Action<string> _report;
        private readonly Dictionary<ulong, FatNode> _nodes = new Dictionary<ulong, FatNode>();
        private readonly Dictionary<ulong, FatNode> _byEntry = new Dictionary<ulong, FatNode>();
        private readonly FatNode _root;
        private readonly byte[] _scratch = new byte[ScratchBytes];
        private ulong _lastNode = IFileSystemDriver.RootNode;
        private string _label = string.Empty;
        private bool _isDamaged;
        private bool _isClean;                              // what the volume says now
        private bool _canBeClean;                           // it said so when it was opened
        private bool _hasFailed;
        private bool _isInfoOld;
        private int _removed;                               // still held

        private FatVolume(VolumeBytes volume, FatGeometry geometry, Action<string> report)
        {
            _volume = volume;
            _geometry = geometry;
            _report = report;
            _table = new FatTable(volume, geometry);
            Directories = new MetadataCache(volume, DirectoryUnits, new ulong[1]);
            _root = new FatNode(IFileSystemDriver.RootNode, isDirectory: true, geometry.RootCluster, 0) { Holds = 1 };
            _nodes.Add(_root.Id, _root);
        }

        public bool HasChanges => _table.Changes != 0 || Directories.ChangedUnits != 0;

        /// <summary>The directories' contents, with their changes.</summary>
        internal MetadataCache Directories { get; }

        private bool IsReadOnly => _volume.IsReadOnly || _isDamaged;

        /// <param name="volume">The volume.</param>
        /// <param name="report">Gets a line for whoever looks after the system.</param>
        /// <param name="status">Why it cannot be used: <see cref="Status.InvalidArgument"/> when it is no FAT32 volume.</param>
        public static FatVolume? Open(VolumeBytes volume, Action<string> report, out Status status)
        {
            var boot = new byte[FatGeometry.BootBytes];
            status = volume.Read(0, boot);
            if (status != Status.Ok)
                return null;
            var geometry = FatGeometry.Read(boot, volume.Length, volume.BlockBytes);
            if (geometry == null)
            {
                status = Status.InvalidArgument;
                return null;
            }

            var opened = new FatVolume(volume, geometry, report);
            status = opened.Prepare();
            return status == Status.Ok ? opened : null;
        }

        public Status Describe(out string format, out string label, out ulong totalBytes, out ulong freeBytes, out uint maxBytes, out bool isReadOnly)
        {
            format = "fat32";
            label = _label;
            totalBytes = (ulong)_geometry.Clusters * _geometry.ClusterBytes;
            freeBytes = (ulong)_table.FreeClusters * _geometry.ClusterBytes;
            maxBytes = MaxRequestBytes;
            isReadOnly = IsReadOnly;
            return Status.Ok;
        }

        public Status Lookup(ulong directory, string name, out ulong node)
        {
            node = 0;
            if (!_nodes.TryGetValue(directory, out var found))
                return Status.InvalidArgument;
            if (name.Length != 0)
            {
                if (!found.IsDirectory)
                    return Status.WrongType;
                var status = Find(found, name, out var entry);
                if (status == Status.Ok)
                    status = Take(entry!, out found);
                if (status != Status.Ok)
                    return status;
            }

            found!.Holds++;
            node = found.Id;
            return Status.Ok;
        }

        public Status Release(ulong node)
        {
            if (!_nodes.TryGetValue(node, out var found) || found == _root && found.Holds == 1)
                return Status.InvalidArgument;
            if (--found.Holds != 0)
                return Status.Ok;
            _nodes.Remove(node);
            if (!found.IsRemoved)
            {
                _byEntry.Remove(found.EntryAt);
                return Status.Ok;
            }

            _removed--;
            return FreeFrom(found.FirstCluster);
        }

        public Status GetAttributes(ulong node, out bool isDirectory, out ulong length, out ulong created, out ulong modified)
        {
            isDirectory = false;
            length = created = modified = 0;
            if (!_nodes.TryGetValue(node, out var found))
                return Status.InvalidArgument;
            isDirectory = found.IsDirectory;
            length = found.Length;
            created = found.Created;
            modified = found.Modified;
            return Status.Ok;
        }

        public Status ReadDirectory(ulong node, ulong position, out ulong next, out string name, out bool isDirectory, out ulong length, out ulong modified)
        {
            next = length = modified = 0;
            name = string.Empty;
            isDirectory = false;
            if (!_nodes.TryGetValue(node, out var directory))
                return Status.InvalidArgument;
            if (!directory.IsDirectory)
                return Status.WrongType;
            if (directory.IsRemoved || position >= DirectoryWalk.MostSlots)
                return Status.NotFound;
            var walk = new DirectoryWalk(this, directory, (uint)position);
            FatEntry? entry;
            do
            {
                var status = walk.Next(out entry);
                if (status != Status.Ok)
                    return status;
            }
            while (entry!.Name.Length == 0);

            next = walk.Slot;
            name = entry.Name;
            isDirectory = entry.IsDirectory;
            length = isDirectory ? 0 : entry.Length;
            modified = entry.Modified;
            return Status.Ok;
        }

        public Status Flush()
        {
            var status = WriteBack();
            if (status != Status.Ok || _volume.IsReadOnly)
                return status;
            if (_hasFailed)
                status = _volume.Flush();
            if (status != Status.Ok)
                return status;
            if (_canBeClean && !_isClean && _removed == 0 || _isInfoOld)
            {
                status = _volume.Barrier();
                if (status == Status.Ok)
                    status = WriteInfo();
                if (status == Status.Ok && _canBeClean && !_isClean && _removed == 0)
                {
                    // What the bit speaks for has to be there first.
                    status = _volume.Barrier();
                    if (status == Status.Ok)
                        status = _table.WriteClean(true);
                    _isClean = status == Status.Ok;
                }
            }

            if (status == Status.Ok)
                status = _volume.Flush();
            _hasFailed = status != Status.Ok;
            return status;
        }

        public Status Finish()
        {
            // Whoever held them has gone.
            var held = new List<FatNode>();
            foreach (var node in _nodes.Values)
                held.Add(node);
            foreach (var node in held)
            {
                if (node == _root)
                    continue;
                node.Holds = 1;
                Release(node.Id);
            }

            return Flush();
        }

        /// <summary>
        /// Clusters that were taken, then the directories, then what is free now. Each waits for the one before it: what is on the volume
        /// never names a cluster that is not taken, nor one that has something else in it by now. What fails stays and comes first next time.
        /// </summary>
        public Status WriteBack()
        {
            if (!HasChanges)
                return Status.Ok;
            // Storage takes nothing after a failure until a flush has gone well.
            var status = _hasFailed ? _volume.Flush() : Status.Ok;
            _hasFailed = true;
            if (status == Status.Ok && _isClean)
            {
                status = _table.WriteClean(false);
                _isClean = status != Status.Ok;
            }

            _isInfoOld = true;
            if (status == Status.Ok)
                status = _table.WriteTaken();
            if (status == Status.Ok && Directories.ChangedUnits != 0)
            {
                // Also behind what the files that they describe contain.
                status = _volume.Barrier();
                if (status == Status.Ok)
                    status = Directories.WriteOut();
            }

            if (status == Status.Ok)
                status = _table.WriteFreed();
            else
                _table.DoubtChanges();
            _hasFailed = status != Status.Ok;
            return status;
        }

        /// <summary>Where a directory's 32-byte place is, and how many more follow it there; <see cref="Status.NotFound"/> past its chain.</summary>
        internal Status FindSlot(FatNode directory, uint slot, out ulong at, out uint here)
        {
            at = here = 0;
            var perCluster = _geometry.ClusterBytes / FatEntry.Bytes;
            var status = Follow(directory, slot / perCluster, out var cluster, out _);
            if (status != Status.Ok)
                return status;
            at = _geometry.PlaceOf(cluster) + slot % perCluster * FatEntry.Bytes;
            here = perCluster - slot % perCluster;
            return Status.Ok;
        }

        private Status Prepare()
        {
            var status = _table.ReadClean(out _isClean);
            if (status != Status.Ok)
                return status;
            _canBeClean = _isClean && !_geometry.IsMarkedDirty;
            var isNoted = false;
            if (_geometry.InfoAt != 0)
            {
                var info = new byte[FatGeometry.BootBytes];
                status = _volume.Read(_geometry.InfoAt, info);
                if (status != Status.Ok)
                    return status;
                if (Le.Read32(info, 0) == InfoFirst && Le.Read32(info, InfoSecondAt) == InfoSecond)
                {
                    var free = Le.Read32(info, InfoFreeAt);
                    isNoted = _canBeClean && free <= _geometry.Clusters;
                    if (isNoted)
                        _table.Believe(free);
                    _table.Next = Le.Read32(info, InfoNextAt);
                }
            }

            if (!_canBeClean)
                _report("the volume was not unmounted, or has errors, and should be checked");
            if (!isNoted)
                status = _table.Count();
            if (status != Status.Ok)
                return status;

            // The label is among the root's entries, most often the first.
            _label = _geometry.Label[0] == 0 ? string.Empty : FatName.FromShort(_geometry.Label, 0, isLabel: true);
            if (_label == "NO NAME")
                _label = string.Empty;
            var walk = new DirectoryWalk(this, _root);
            while (walk.Label == null && (status = walk.Next(out _)) == Status.Ok)
            {
            }

            _label = walk.Label ?? _label;
            return status == Status.NotFound ? Status.Ok : status;
        }

        private Status WriteInfo()
        {
            if (!_isInfoOld || _geometry.InfoAt == 0)
                return Status.Ok;
            var info = new byte[FatGeometry.BootBytes];
            var status = _volume.Read(_geometry.InfoAt, info);
            if (status != Status.Ok || Le.Read32(info, 0) != InfoFirst || Le.Read32(info, InfoSecondAt) != InfoSecond)
                return status;
            Le.Write32(info, InfoFreeAt, _table.FreeClusters);
            Le.Write32(info, InfoNextAt, _table.Next);
            status = _volume.Write(_geometry.InfoAt, info);
            _isInfoOld = status != Status.Ok;
            return status;
        }

        // Something on the volume cannot be true. More changes could only make it worse.
        private Status Damage(string what)
        {
            if (!_isDamaged)
                _report(what + ": the volume is damaged, and read-only from now on");
            _isDamaged = true;
            _canBeClean = false;
            return Status.DeviceError;
        }

        private Status Find(FatNode directory, string name, out FatEntry? entry)
        {
            entry = null;
            if (directory.IsRemoved)
                return Status.NotFound;
            var walk = new DirectoryWalk(this, directory);
            while (true)
            {
                var status = walk.Next(out entry);
                if (status != Status.Ok || entry!.IsCalled(name))
                    return status;
            }
        }

        // The node of an entry; without a hold when it is new, so for the caller to hold or forget.
        private Status Take(FatEntry entry, out FatNode? node)
        {
            if (_byEntry.TryGetValue(entry.At, out node))
                return Status.Ok;
            var first = entry.FirstCluster;
            if (first == 0 ? entry.IsDirectory || entry.Length != 0 : !_geometry.IsCluster(first) || first == _geometry.RootCluster)
                return Damage("a file that begins nowhere");
            node = new FatNode(++_lastNode, entry.IsDirectory, first, entry.IsDirectory ? 0 : entry.Length)
            {
                EntryAt = entry.At,
                Created = entry.Created,
                Modified = entry.Modified,
                IsProtected = (entry.Raw[11] & FatEntry.ReadOnly) != 0,
            };
            _nodes.Add(node.Id, node);
            _byEntry.Add(entry.At, node);
            return Status.Ok;
        }

        private void Forget(FatNode node)
        {
            if (node.Holds != 0)
                return;
            _nodes.Remove(node.Id);
            _byEntry.Remove(node.EntryAt);
        }

        // The cluster at `index` of a chain. When it ends before that, NotFound, and `cluster` is the last one, 0 for none, at `reached`.
        private Status Follow(FatNode node, uint index, out uint cluster, out uint reached)
        {
            cluster = node.Nearest(index, out reached);
            if (cluster == 0)
                return Status.NotFound;
            while (reached < index)
            {
                var status = _table.Follow(cluster, out var next);
                if (status == Status.InvalidArgument || reached > _geometry.Clusters)
                    return Damage("a chain of clusters that leads nowhere");
                if (status != Status.Ok)
                    return status;
                if (next == 0)
                    return Status.NotFound;
                cluster = next;
                node.Learn(++reached, cluster);
            }

            return Status.Ok;
        }

        // Up to `count` bytes of a file that lie in a row on the volume. All of them have clusters, or the volume is damaged.
        private Status FindBytes(FatNode node, ulong offset, uint count, out ulong at, out uint here)
        {
            at = here = 0;
            var index = (uint)(offset / _geometry.ClusterBytes);
            var skip = (uint)(offset % _geometry.ClusterBytes);
            var status = Follow(node, index, out var first, out _);
            if (status != Status.Ok)
                return status == Status.NotFound ? Damage("a file that is longer than its clusters") : status;
            at = _geometry.PlaceOf(first) + skip;
            here = _geometry.ClusterBytes - skip;
            for (uint more = 1; here < count; more++, here += _geometry.ClusterBytes)
            {
                status = Follow(node, index + more, out var next, out _);
                if (status == Status.NotFound)
                    return Damage("a file that is longer than its clusters");
                if (status != Status.Ok)
                    return status;
                if (next != first + more)
                    break;
            }

            here = here < count ? here : count;
            return Status.Ok;
        }
    }
}
