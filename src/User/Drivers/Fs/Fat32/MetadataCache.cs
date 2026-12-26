#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;

namespace DotKernel.Drivers.Fs.Fat32
{
    /// <summary>
    /// Pieces of a volume that are read often and changed in memory (#76): directories, or the FAT. Changes stay here, by sectors of 512
    /// bytes so that no neighbour is touched, until <see cref="WriteOut"/>; what is changed makes no room for anything else.
    /// </summary>
    internal sealed class MetadataCache
    {
        private const int UnitBytes = 4096;
        private const int SectorBytes = 512;

        private readonly VolumeBytes _volume;
        private readonly ulong[] _copies;
        private readonly int _capacity;
        private readonly Dictionary<ulong, Unit> _units = new Dictionary<ulong, Unit>();
        private readonly List<Unit> _changed = new List<Unit>();
        private ulong _uses;

        /// <param name="volume">What is cached.</param>
        /// <param name="units">How many pieces of 4 KiB to keep.</param>
        /// <param name="copies">How far behind each place its copies are, each of which is written; the first is 0, the place itself.</param>
        public MetadataCache(VolumeBytes volume, int units, ulong[] copies)
        {
            _volume = volume;
            _capacity = units;
            _copies = copies;
        }

        public int ChangedUnits => _changed.Count;

        public Status Read(ulong offset, Span<byte> into)
        {
            for (var done = 0; done < into.Length;)
            {
                var status = Find(offset + (ulong)done, out var unit, out var at);
                if (status != Status.Ok)
                    return status;
                var count = Here(at, into.Length - done);
                unit!.Data.AsSpan(at, count).CopyTo(into.Slice(done, count));
                done += count;
            }

            return Status.Ok;
        }

        /// <summary>After anything but Ok nothing has changed, when it is all in one piece.</summary>
        public Status Change(ulong offset, ReadOnlySpan<byte> from)
        {
            for (var done = 0; done < from.Length;)
            {
                var status = Find(offset + (ulong)done, out var unit, out var at);
                if (status != Status.Ok)
                    return status;
                var count = Here(at, from.Length - done);
                from.Slice(done, count).CopyTo(unit!.Data.AsSpan(at, count));
                if (unit.Dirty == 0)
                    _changed.Add(unit);
                for (var sector = at / SectorBytes; sector <= (at + count - 1) / SectorBytes; sector++)
                    unit.Dirty |= (byte)(1 << sector);
                done += count;
            }

            return Status.Ok;
        }

        /// <summary>
        /// Zeros in whole sectors, straight to the volume, whose changes go on being changes around them: for a new directory's cluster,
        /// which was something else before.
        /// </summary>
        public Status Clear(ulong offset, uint count)
        {
            for (var at = offset; at < offset + count;)
            {
                var within = (int)(at % UnitBytes);
                var here = Here(within, (int)(offset + count - at));
                if (_units.TryGetValue(at / UnitBytes, out var unit))
                    unit.Data.AsSpan(within, here).Clear();
                at += (uint)here;
            }

            return _volume.WriteZeros(offset, count);
        }

        /// <summary>Hands every change to the volume; what it does not take stays a change.</summary>
        public Status WriteOut()
        {
            _changed.Sort((a, b) => a.Number.CompareTo(b.Number));
            foreach (var copy in _copies)
            {
                foreach (var unit in _changed)
                {
                    for (var first = 0; first < UnitBytes / SectorBytes;)
                    {
                        if ((unit.Dirty >> first & 1) == 0)
                        {
                            first++;
                            continue;
                        }

                        var end = first + 1;
                        while (end < UnitBytes / SectorBytes && (unit.Dirty >> end & 1) != 0)
                            end++;
                        var status = _volume.Write(unit.Number * UnitBytes + (ulong)(first * SectorBytes) + copy, unit.Data.AsSpan(first * SectorBytes, (end - first) * SectorBytes));
                        if (status != Status.Ok)
                            return status;
                        first = end;
                    }
                }
            }

            foreach (var unit in _changed)
                unit.Dirty = 0;
            _changed.Clear();
            return Status.Ok;
        }

        private static int Here(int at, int count) => count < UnitBytes - at ? count : UnitBytes - at;

        private Status Find(ulong offset, out Unit? unit, out int at)
        {
            var number = offset / UnitBytes;
            at = (int)(offset % UnitBytes);
            if (!_units.TryGetValue(number, out unit))
            {
                var data = new byte[UnitBytes];
                var start = number * UnitBytes;
                var there = start < _volume.Length ? _volume.Length - start : 0;
                var status = _volume.Read(start, data.AsSpan(0, there < UnitBytes ? (int)there : UnitBytes));
                if (status == Status.Ok && (ulong)at >= there)
                    status = Status.InvalidArgument;
                if (status != Status.Ok)
                    return status;
                MakeRoom();
                unit = new Unit(number, data);
                _units[number] = unit;
            }

            unit.LastUse = ++_uses;
            return Status.Ok;
        }

        private void MakeRoom()
        {
            if (_units.Count - _changed.Count < _capacity)
                return;
            Unit? oldest = null;
            foreach (var unit in _units.Values)
            {
                if (unit.Dirty == 0 && (oldest == null || unit.LastUse < oldest.LastUse))
                    oldest = unit;
            }

            if (oldest != null)
                _units.Remove(oldest.Number);
        }

        private sealed class Unit
        {
            public Unit(ulong number, byte[] data)
            {
                Number = number;
                Data = data;
            }

            public ulong Number { get; }

            public byte[] Data { get; }

            /// <summary>A bit for each changed sector.</summary>
            public byte Dirty { get; set; }

            public ulong LastUse { get; set; }
        }
    }
}
