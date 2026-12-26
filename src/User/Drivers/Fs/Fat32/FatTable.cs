#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;

namespace DotKernel.Drivers.Fs.Fat32
{
    /// <summary>
    /// The file allocation table (#76): for each cluster the next one of its chain. Changes are kept apart from what is on the volume, by
    /// what has to be on it before them (<see cref="FatVolume.WriteBack"/> puts the directories in their midst):
    /// <list type="number">
    /// <item><see cref="WriteTaken"/>: clusters that were free, linked to each other, and then the links from older ones to them;</item>
    /// <item><see cref="WriteFreed"/>: chains that end earlier, and then the clusters that are free.</item>
    /// </list>
    /// A cluster that was freed is not given out again before that is written: until then a directory on the volume may name it.
    /// </summary>
    internal sealed class FatTable
    {
        public const uint End = 0x0FFF_FFFF;

        private const uint ValueMask = 0x0FFF_FFFF;
        private const uint FirstEnd = 0x0FFF_FFF8;
        private const uint CleanBit = 0x0800_0000;          // of the entry of cluster 1
        private const int CachedUnits = 32;
        private const int ScanBytes = 64 * 1024;

        private readonly VolumeBytes _volume;
        private readonly FatGeometry _geometry;
        private readonly MetadataCache _cache;
        private readonly Dictionary<uint, Change> _changes = new Dictionary<uint, Change>();
        private readonly byte[] _entry = new byte[4];
        private uint _next;
        private bool _isUnsure;

        public FatTable(VolumeBytes volume, FatGeometry geometry)
        {
            _volume = volume;
            _geometry = geometry;
            _cache = new MetadataCache(volume, CachedUnits, geometry.Copies);
            _next = FatGeometry.FirstCluster;
        }

        public int Changes => _changes.Count;

        /// <summary>What <see cref="Count"/> found or somebody else wrote down, kept up to date.</summary>
        public uint FreeClusters { get; private set; }

        /// <summary>Whether that is known to be right.</summary>
        public bool IsCounted { get; private set; }

        /// <summary>Where to look for free clusters first.</summary>
        public uint Next
        {
            get => _next;
            set => _next = _geometry.IsCluster(value) ? value : FatGeometry.FirstCluster;
        }

        /// <summary>Somebody's note of the free clusters, which is believed until it is seen to be wrong.</summary>
        public void Believe(uint freeClusters) => FreeClusters = freeClusters <= _geometry.Clusters ? freeClusters : _geometry.Clusters;

        /// <summary>What follows a cluster of a chain: another, or 0 past the last. <see cref="Status.InvalidArgument"/> for anything that is no link.</summary>
        public Status Follow(uint cluster, out uint next)
        {
            var status = Get(cluster, out next);
            if (status != Status.Ok)
                return status;
            if (next >= FirstEnd)
                next = 0;
            else if (!_geometry.IsCluster(next))
                status = Status.InvalidArgument;
            return status;
        }

        /// <summary>Links the last cluster of a chain to a new one, or ends a chain there.</summary>
        public Status Link(uint cluster, uint next) => Set(cluster, next);

        /// <summary>Whether <paramref name="cluster"/> ends a chain here that goes on on the volume, so that it cannot be made longer yet.</summary>
        public bool IsCut(uint cluster) => _changes.TryGetValue(cluster, out var change) && change.Old != 0 && change.Value >= FirstEnd && (_isUnsure || change.Old < FirstEnd);

        /// <summary>Frees one cluster and says what followed it, 0 for nothing.</summary>
        public Status Free(uint cluster, out uint next)
        {
            var status = Follow(cluster, out next);
            if (status != Status.Ok)
                return status;
            status = Set(cluster, 0);
            if (status == Status.Ok && FreeClusters < _geometry.Clusters)
                FreeClusters++;
            return status;
        }

        /// <summary>
        /// Takes up to <paramref name="count"/> free clusters in a row, linked to each other: behind <paramref name="after"/> if that is
        /// free, or else the first there are from where the last search ended. <see cref="Status.NoSpace"/> when none is free;
        /// <paramref name="isLater"/> then says that some will be once the changes are written.
        /// </summary>
        public Status Take(uint after, uint count, out uint first, out uint taken, out bool isLater)
        {
            first = taken = 0;
            isLater = false;
            var status = Status.Ok;
            var isFree = false;
            if (after != 0 && _geometry.IsCluster(after + 1))
            {
                first = after + 1;
                status = IsFree(first, ref isLater, out isFree);
            }

            if (!isFree)
                first = _next;
            for (uint looked = 0; status == Status.Ok && !isFree && looked < _geometry.Clusters; looked++)
            {
                status = IsFree(first, ref isLater, out isFree);
                if (!isFree)
                    first = _geometry.IsCluster(first + 1) ? first + 1 : FatGeometry.FirstCluster;
            }

            if (status != Status.Ok)
                return status;
            if (!isFree)
            {
                if (!isLater)
                    FreeClusters = 0;
                return Status.NoSpace;
            }

            var ignored = false;
            for (taken = 1; taken < count && _geometry.IsCluster(first + taken); taken++)
            {
                status = IsFree(first + taken, ref ignored, out isFree);
                if (status != Status.Ok)
                    return status;
                if (!isFree)
                    break;
            }

            for (uint i = 0; i < taken; i++)
            {
                status = Set(first + i, i + 1 == taken ? End : first + i + 1);
                if (status != Status.Ok)
                    return status;                          // not on the volume, so only the free count is wrong
            }

            FreeClusters = FreeClusters > taken ? FreeClusters - taken : 0;
            Next = first + taken;
            return Status.Ok;
        }

        /// <summary>Counts the free clusters. With no changes to write.</summary>
        public Status Count()
        {
            uint free = 0;
            var bytes = new byte[ScanBytes];
            ulong length = ((ulong)_geometry.Clusters + FatGeometry.FirstCluster) * 4;
            for (ulong at = 0; at < length; at += ScanBytes)
            {
                var count = length - at < ScanBytes ? (int)(length - at) : ScanBytes;
                var status = _volume.Read(_geometry.FatAt + at, bytes.AsSpan(0, count));
                if (status != Status.Ok)
                    return status;
                for (var i = at == 0 ? (int)FatGeometry.FirstCluster * 4 : 0; i < count; i += 4)
                    free += (Le.Read32(bytes, i) & ValueMask) == 0 ? 1u : 0;
            }

            FreeClusters = free;
            IsCounted = true;
            return Status.Ok;
        }

        /// <summary>Whether the volume says that everything on it belongs together.</summary>
        public Status ReadClean(out bool isClean)
        {
            var status = ReadOld(1, out var value);
            isClean = (value & CleanBit) != 0;
            return status;
        }

        public Status WriteClean(bool isClean)
        {
            var status = _cache.Read(PlaceOf(1), _entry);
            if (status != Status.Ok)
                return status;
            var value = Le.Read32(_entry, 0);
            Le.Write32(_entry, 0, isClean ? value | CleanBit : value & ~CleanBit);
            status = _cache.Change(PlaceOf(1), _entry);
            return status == Status.Ok ? _cache.WriteOut() : status;
        }

        /// <summary>The first group: nothing on the volume names these clusters yet, and then the ends of chains do.</summary>
        public Status WriteTaken()
        {
            var status = Write(change => change.Old == 0 && change.Value != 0);
            return status == Status.Ok ? Write(change => change.Old != 0 && change.Value != 0 && change.Value < FirstEnd) : status;
        }

        /// <summary>The second group: nothing on the volume names these clusters any more, once the chains end before them.</summary>
        public Status WriteFreed()
        {
            var status = Write(change => change.Old != 0 && change.Value >= FirstEnd);
            if (status == Status.Ok)
                status = Write(change => change.Value == 0);
            _isUnsure = status != Status.Ok;
            return status;
        }

        /// <summary>Part of a group may be on the volume and part not: nothing counts as unchanged now.</summary>
        public void DoubtChanges() => _isUnsure = true;

        private Status Get(uint cluster, out uint value)
        {
            if (!_changes.TryGetValue(cluster, out var change))
                return ReadOld(cluster, out value);
            value = change.Value;
            return Status.Ok;
        }

        private Status Set(uint cluster, uint value)
        {
            if (!_changes.TryGetValue(cluster, out var change))
            {
                var status = ReadOld(cluster, out var old);
                if (status != Status.Ok)
                    return status;
                change.Old = old;
            }

            change.Value = value;
            // One that was taken and freed again stays: it may have been a directory, whose changes are still to be written.
            if (value == change.Old && value != 0 && !_isUnsure)
                _changes.Remove(cluster);
            else
                _changes[cluster] = change;
            return Status.Ok;
        }

        private Status IsFree(uint cluster, ref bool isLater, out bool isFree)
        {
            var status = Get(cluster, out var value);
            isFree = status == Status.Ok && value == 0;
            if (isFree && _changes.ContainsKey(cluster))
            {
                isFree = false;
                isLater = true;
            }

            return status;
        }

        // Those of one kind, each group behind a barrier.
        private Status Write(Predicate<Change> isMeant)
        {
            var clusters = new List<uint>();
            foreach (var pair in _changes)
            {
                if (isMeant(pair.Value))
                    clusters.Add(pair.Key);
            }

            if (clusters.Count == 0)
                return Status.Ok;
            clusters.Sort((a, b) => a.CompareTo(b));
            var status = _volume.Barrier();
            for (var i = 0; status == Status.Ok && i < clusters.Count; i++)
            {
                status = _cache.Read(PlaceOf(clusters[i]), _entry);
                if (status != Status.Ok)
                    break;
                // The top four bits are nobody's, and stay as they are.
                Le.Write32(_entry, 0, Le.Read32(_entry, 0) & ~ValueMask | _changes[clusters[i]].Value);
                status = _cache.Change(PlaceOf(clusters[i]), _entry);
            }

            if (status == Status.Ok)
                status = _cache.WriteOut();
            for (var i = 0; status == Status.Ok && i < clusters.Count; i++)
                _changes.Remove(clusters[i]);
            return status;
        }

        private Status ReadOld(uint cluster, out uint value)
        {
            var status = _cache.Read(PlaceOf(cluster), _entry);
            value = Le.Read32(_entry, 0) & ValueMask;
            return status;
        }

        private ulong PlaceOf(uint cluster) => _geometry.FatAt + (ulong)cluster * 4;

        private struct Change
        {
            public uint Old;
            public uint Value;
        }
    }
}
