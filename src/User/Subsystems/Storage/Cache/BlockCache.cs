#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.StorageSubsystem
{
    /// <summary>
    /// A write-back cache of one disk (#71), in units of 4 KiB with a valid and a dirty bit for each block, so a write never needs its
    /// neighbours read, nor touches them on the disk. Not thread-safe: the disk's gate is held around each call.
    /// <list type="bullet">
    /// <item>Changes belong to epochs, which <see cref="Barrier"/> ends. An epoch is written and flushed before the next is begun, and
    /// a block changed in one epoch is not changed again in another while the first is not on the medium.</item>
    /// <item>A change is forgotten only once the disk has confirmed a flush after it was written. Until then a failure leaves it here,
    /// and <see cref="Write"/>, <see cref="Barrier"/> and <see cref="Flush"/> fail until a later try succeeds.</item>
    /// <item>At most half of the units hold changes, so a read always finds room and never has to write.</item>
    /// </list>
    /// </summary>
    internal sealed class BlockCache
    {
        public const int UnitBytes = 4096;

        private readonly IDiskLink _disk;
        private readonly int _capacity;
        private readonly int _blockBytes;
        private readonly uint _perUnit;
        private readonly uint _unitsAtOnce;
        private readonly Dictionary<ulong, Unit> _units = new Dictionary<ulong, Unit>();
        private readonly List<Unit> _changed = new List<Unit>();
        private Unit? _newest;
        private Unit? _oldest;
        private ulong _epoch = 1;
        private ulong _changedSince;

        /// <param name="disk">The disk, which nobody else writes to.</param>
        /// <param name="units">How many units it may hold, at least twice what one request can touch.</param>
        public BlockCache(IDiskLink disk, int units)
        {
            _disk = disk;
            _capacity = units;
            _blockBytes = (int)disk.BlockBytes;
            _perUnit = (uint)(UnitBytes / _blockBytes);
            var atOnce = disk.MaxBlocks / _perUnit;
            _unitsAtOnce = atOnce == 0 ? 1 : atOnce > (uint)units / 2 ? (uint)units / 2 : atOnce;
        }

        /// <summary>Whether some change is not known to be on the medium.</summary>
        public bool HasChanges => _changed.Count != 0;

        /// <summary>How many units hold such changes.</summary>
        public int ChangedUnits => _changed.Count;

        public int Units => _units.Count;

        /// <summary>The last attempt to write changes back failed, and none has succeeded since.</summary>
        public bool HasFailed { get; private set; }

        /// <summary>Whether the oldest change, or the last failed attempt, is <paramref name="age"/> old.</summary>
        public bool IsDue(ulong now, ulong age) => HasChanges && now - _changedSince >= age;

        /// <summary>Copies blocks to the start of <paramref name="into"/>, from the cache or through it. The range must be on the disk.</summary>
        public Status Read(ulong block, uint count, PageBuffer into)
        {
            var end = block + count;
            for (var at = block; at < end;)
            {
                var number = at / _perUnit;
                var first = (int)(at % _perUnit);
                var blocks = BlocksHere(at, end);
                var offset = (int)(at - block) * _blockBytes;
                var status = Status.Ok;
                if (!_units.TryGetValue(number, out var unit))
                {
                    status = Fill(number, (end - 1) / _perUnit);
                    if (status == Status.Ok)
                        unit = _units[number];
                }
                else if ((unit.Valid & Mask(first, blocks)) != Mask(first, blocks))
                {
                    status = Complete(unit);
                }

                if (status == Status.Ok)
                {
                    Touch(unit!);
                    status = into.Write(offset, unit!.Data.AsSpan(first * _blockBytes, blocks * _blockBytes));
                }
                else if (status == Status.DeviceError)
                {
                    // Perhaps a neighbour cannot be read that nobody asked for.
                    status = ReadEach(at, blocks, unit, into, offset);
                }

                if (status != Status.Ok)
                    return status;
                at += (uint)blocks;
            }

            return Status.Ok;
        }

        /// <summary>Takes blocks from the start of <paramref name="from"/>. The range must be on the disk.</summary>
        public Status Write(ulong block, uint count, PageBuffer from, ulong now)
        {
            if (HasFailed)
                return Status.DeviceError;
            var end = block + count;
            for (var at = block; at < end;)
            {
                var number = at / _perUnit;
                var first = (int)(at % _perUnit);
                var blocks = BlocksHere(at, end);
                _units.TryGetValue(number, out var unit);
                var isChanged = unit != null && unit.Dirty != 0;
                if (isChanged ? unit!.Epoch != _epoch : _changed.Count >= _capacity / 2)
                {
                    var settled = Settle(now);
                    if (settled != Status.Ok)
                        return settled;
                    isChanged = false;
                }

                unit ??= Add(number);
                var status = from.Read((int)(at - block) * _blockBytes, unit.Data.AsSpan(first * _blockBytes, blocks * _blockBytes));
                if (status != Status.Ok)
                    return status;
                if (!isChanged)
                {
                    if (_changed.Count == 0)
                        _changedSince = now;
                    _changed.Add(unit);
                    unit.Epoch = _epoch;
                }

                unit.Valid |= Mask(first, blocks);
                unit.Dirty |= Mask(first, blocks);
                Touch(unit);
                at += (uint)blocks;
            }

            return Status.Ok;
        }

        /// <summary>What was written before this reaches the medium before anything written after it.</summary>
        public Status Barrier()
        {
            if (HasFailed)
                return Status.DeviceError;
            if (HasChanges)
                _epoch++;
            return Status.Ok;
        }

        /// <summary>Every change is on the medium when this gives Ok.</summary>
        public Status Flush(ulong now) => Settle(now);

        // Writes every change, epoch by epoch, each flushed before the next. What failed stays.
        private Status Settle(ulong now)
        {
            if (!HasChanges)
                return Status.Ok;
            _changed.Sort(Compare);
            for (var from = 0; from < _changed.Count;)
            {
                var to = from;
                while (to < _changed.Count && _changed[to].Epoch == _changed[from].Epoch)
                    to++;
                var status = WriteUnits(from, to);
                if (status == Status.Ok)
                    status = _disk.Flush();
                if (status != Status.Ok)
                {
                    _changed.RemoveRange(0, from);
                    _changedSince = now;
                    HasFailed = true;
                    return status;
                }

                for (; from < to; from++)
                    _changed[from].Dirty = 0;
            }

            _changed.Clear();
            HasFailed = false;
            return Status.Ok;
        }

        // The changed blocks of units that are in order, as few requests as they allow.
        private Status WriteUnits(int from, int to)
        {
            ulong start = 0;
            uint length = 0;
            for (var i = from; i < to; i++)
            {
                var unit = _changed[i];
                for (var bit = 0; bit < (int)_perUnit; bit++)
                {
                    if ((unit.Dirty >> bit & 1) == 0)
                        continue;
                    var block = unit.Number * _perUnit + (uint)bit;
                    if (length != 0 && (block != start + length || length == _disk.MaxBlocks))
                    {
                        var written = _disk.Write(start, length);
                        if (written != Status.Ok)
                            return written;
                        length = 0;
                    }

                    if (length == 0)
                        start = block;
                    var status = _disk.Put((int)length * _blockBytes, unit.Data.AsSpan(bit * _blockBytes, _blockBytes));
                    if (status != Status.Ok)
                        return status;
                    length++;
                }
            }

            return length == 0 ? Status.Ok : _disk.Write(start, length);
        }

        // Reads the units from `number` that are not here, up to `last` or what one request takes.
        private Status Fill(ulong number, ulong last)
        {
            uint units = 1;
            while (units < _unitsAtOnce && number + units <= last && !_units.ContainsKey(number + units))
                units++;
            var block = number * _perUnit;
            var count = ClipToDisk(block, units * _perUnit);
            if (count > _disk.MaxBlocks)
                return ReadPieces(number, count);
            var status = _disk.Read(block, count);
            for (uint i = 0; status == Status.Ok && i < units; i++)
            {
                var unit = Add(number + i);
                var here = ClipToDisk(unit.Number * _perUnit, _perUnit);
                status = _disk.Take((int)i * UnitBytes, unit.Data.AsSpan(0, (int)here * _blockBytes));
                if (status == Status.Ok)
                    unit.Valid = Mask(0, (int)here);
            }

            return status;
        }

        // One unit from a disk that takes less than a unit at once.
        private Status ReadPieces(ulong number, uint count)
        {
            var unit = Add(number);
            for (uint done = 0; done < count;)
            {
                var piece = count - done < _disk.MaxBlocks ? count - done : _disk.MaxBlocks;
                var status = _disk.Read(number * _perUnit + done, piece);
                if (status == Status.Ok)
                    status = _disk.Take(0, unit.Data.AsSpan((int)done * _blockBytes, (int)piece * _blockBytes));
                if (status != Status.Ok)
                    return status;
                unit.Valid |= Mask((int)done, (int)piece);
                done += piece;
            }

            return Status.Ok;
        }

        // Reads what a unit lacks, each run of blocks for itself: the others may be newer than the disk's.
        private Status Complete(Unit unit)
        {
            var block = unit.Number * _perUnit;
            var count = (int)ClipToDisk(block, _perUnit);
            for (var bit = 0; bit < count;)
            {
                if ((unit.Valid >> bit & 1) != 0)
                {
                    bit++;
                    continue;
                }

                var length = 1;
                while (bit + length < count && (uint)length < _disk.MaxBlocks && (unit.Valid >> (bit + length) & 1) == 0)
                    length++;
                var status = _disk.Read(block + (uint)bit, (uint)length);
                if (status == Status.Ok)
                    status = _disk.Take(0, unit.Data.AsSpan(bit * _blockBytes, length * _blockBytes));
                if (status != Status.Ok)
                    return status;
                unit.Valid |= Mask(bit, length);
                bit += length;
            }

            return Status.Ok;
        }

        private Status ReadEach(ulong block, int count, Unit? unit, PageBuffer into, int offset)
        {
            var one = new byte[_blockBytes];
            for (var i = 0; i < count; i++)
            {
                var bit = (int)((block + (uint)i) % _perUnit);
                ReadOnlySpan<byte> data = one;
                if (unit != null && (unit.Valid >> bit & 1) != 0)
                {
                    data = unit.Data.AsSpan(bit * _blockBytes, _blockBytes);
                }
                else
                {
                    var status = _disk.Read(block + (uint)i, 1);
                    if (status == Status.Ok)
                        status = _disk.Take(0, one);
                    if (status != Status.Ok)
                        return status;
                }

                var copied = into.Write(offset + i * _blockBytes, data);
                if (copied != Status.Ok)
                    return copied;
            }

            return Status.Ok;
        }

        // A unit with nothing in it; the one used longest ago makes room, unless it has changes.
        private Unit Add(ulong number)
        {
            Unit unit;
            if (_units.Count < _capacity)
            {
                unit = new Unit();
            }
            else
            {
                unit = _oldest!;
                while (unit.Dirty != 0)
                    unit = unit.Newer!;
                _units.Remove(unit.Number);
                Unlink(unit);
                unit.Valid = 0;
            }

            unit.Number = number;
            _units[number] = unit;
            Link(unit);
            return unit;
        }

        private void Touch(Unit unit)
        {
            if (unit == _newest)
                return;
            Unlink(unit);
            Link(unit);
        }

        private void Link(Unit unit)
        {
            unit.Older = _newest;
            unit.Newer = null;
            if (_newest != null)
                _newest.Newer = unit;
            _newest = unit;
            _oldest ??= unit;
        }

        private void Unlink(Unit unit)
        {
            if (unit.Older != null)
                unit.Older.Newer = unit.Newer;
            else
                _oldest = unit.Newer;
            if (unit.Newer != null)
                unit.Newer.Older = unit.Older;
            else
                _newest = unit.Older;
        }

        private static int Compare(Unit a, Unit b) => a.Epoch != b.Epoch ? a.Epoch.CompareTo(b.Epoch) : a.Number.CompareTo(b.Number);

        private int BlocksHere(ulong at, ulong end)
        {
            var left = _perUnit - at % _perUnit;
            return (int)(end - at < left ? end - at : left);
        }

        private uint ClipToDisk(ulong block, uint count) => _disk.Blocks - block < count ? (uint)(_disk.Blocks - block) : count;

        private static byte Mask(int first, int count) => (byte)(((1 << count) - 1) << first);

        private sealed class Unit
        {
            public byte[] Data { get; } = new byte[UnitBytes];

            public ulong Number { get; set; }

            public byte Valid { get; set; }

            public byte Dirty { get; set; }

            /// <summary>When it was changed; means nothing while it has no changes.</summary>
            public ulong Epoch { get; set; }

            public Unit? Older { get; set; }

            public Unit? Newer { get; set; }
        }
    }
}
