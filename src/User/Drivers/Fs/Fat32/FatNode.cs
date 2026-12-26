#nullable enable
using System.Collections.Generic;

namespace DotKernel.Drivers.Fs.Fat32
{
    /// <summary>A file or directory in use (#76), with as much of its chain of clusters as has been followed.</summary>
    internal sealed class FatNode
    {
        private const int MostRuns = 512;

        private readonly List<Run> _runs = new List<Run>();
        private uint _known;                                // clusters from the start that the runs have
        private uint _cursorIndex;                          // beyond them, the last one that was looked for
        private uint _cursorCluster;

        public FatNode(ulong id, bool isDirectory, uint firstCluster, uint length)
        {
            Id = id;
            IsDirectory = isDirectory;
            FirstCluster = firstCluster;
            Length = length;
        }

        public ulong Id { get; }

        public bool IsDirectory { get; }

        /// <summary>0 for none.</summary>
        public uint FirstCluster { get; private set; }

        /// <summary>A file's bytes; 0 for a directory.</summary>
        public uint Length { get; set; }

        /// <summary>Where its short entry is on the volume; 0 for the root, and for what was removed.</summary>
        public ulong EntryAt { get; set; }

        public ulong Created { get; set; }

        public ulong Modified { get; set; }

        /// <summary>The attribute that forbids to change it.</summary>
        public bool IsProtected { get; set; }

        public bool IsRemoved { get; set; }

        public ulong Holds { get; set; }

        /// <summary>The cluster at <paramref name="index"/> of its chain, or the nearest known one before it; <paramref name="at"/> says which. 0 when it has none.</summary>
        public uint Nearest(uint index, out uint at)
        {
            at = 0;
            if (FirstCluster == 0)
                return 0;
            if (index < _known)
            {
                int low = 0, high = _runs.Count - 1;
                while (low < high)
                {
                    var middle = (low + high + 1) / 2;
                    if (_runs[middle].Index <= index)
                        low = middle;
                    else
                        high = middle - 1;
                }

                at = index;
                return _runs[low].Cluster + (index - _runs[low].Index);
            }

            if (_known == 0)
                Learn(0, FirstCluster);
            if (_cursorCluster != 0 && _cursorIndex >= _known && _cursorIndex <= index)
            {
                at = _cursorIndex;
                return _cursorCluster;
            }

            var last = _runs[_runs.Count - 1];
            at = _known - 1;
            return last.Cluster + last.Count - 1;
        }

        /// <summary>The chain has <paramref name="cluster"/> at <paramref name="index"/>, right after what <see cref="Nearest"/> gave.</summary>
        public void Learn(uint index, uint cluster)
        {
            if (index == 0)
                FirstCluster = cluster;
            if (index == _known)
            {
                var last = _runs.Count - 1;
                if (last >= 0 && _runs[last].Cluster + _runs[last].Count == cluster)
                {
                    _runs[last] = new Run(_runs[last].Index, _runs[last].Cluster, _runs[last].Count + 1);
                    _known++;
                    return;
                }

                if (_runs.Count < MostRuns)
                {
                    _runs.Add(new Run(index, cluster, 1));
                    _known++;
                    return;
                }
            }

            _cursorIndex = index;
            _cursorCluster = cluster;
        }

        /// <summary>The chain has only its first <paramref name="clusters"/> left.</summary>
        public void Cut(uint clusters)
        {
            _cursorIndex = _cursorCluster = 0;
            if (clusters == 0)
                FirstCluster = 0;
            while (_runs.Count > 0 && _runs[_runs.Count - 1].Index >= clusters)
                _runs.RemoveAt(_runs.Count - 1);
            if (_known <= clusters)
                return;
            _known = clusters;
            if (_runs.Count == 0)
                return;
            var last = _runs[_runs.Count - 1];
            _runs[_runs.Count - 1] = new Run(last.Index, last.Cluster, clusters - last.Index);
        }

        private readonly struct Run
        {
            public readonly uint Index;
            public readonly uint Cluster;
            public readonly uint Count;

            public Run(uint index, uint cluster, uint count)
            {
                Index = index;
                Cluster = cluster;
                Count = count;
            }
        }
    }
}
