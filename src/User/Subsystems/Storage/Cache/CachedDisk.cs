#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.StorageSubsystem
{
    /// <summary>A disk behind its cache (#71), for the thread that serves its volumes and the one that writes changes back in time.</summary>
    internal sealed class CachedDisk
    {
        private readonly IDiskLink _disk;
        private readonly BlockCache _cache;
        private readonly Func<ulong> _now;
        private readonly Action _changed;
        private Lock _lock = new Lock();
        private bool _isReleased;

        /// <param name="disk">The disk, which nobody else writes to.</param>
        /// <param name="units">How many 4 KiB units its cache holds.</param>
        /// <param name="now">The time in nanoseconds.</param>
        /// <param name="changed">Called when there is something to write back that was not there before.</param>
        public CachedDisk(IDiskLink disk, int units, Func<ulong> now, Action changed)
        {
            _disk = disk;
            _cache = new BlockCache(disk, units);
            _now = now;
            _changed = changed;
        }

        public ulong Blocks => _disk.Blocks;

        public uint BlockBytes => _disk.BlockBytes;

        public bool IsReadOnly => _disk.IsReadOnly;

        public Status Read(ulong block, uint count, PageBuffer into)
        {
            _lock.Enter();
            var status = _isReleased ? Status.DeviceRemoved : _cache.Read(block, count, into);
            _lock.Exit();
            return status;
        }

        public Status Write(ulong block, uint count, PageBuffer from)
        {
            _lock.Enter();
            var had = _cache.HasChanges;
            var status = _isReleased ? Status.DeviceRemoved : _cache.Write(block, count, from, _now());
            var isNew = !had && _cache.HasChanges;
            _lock.Exit();
            if (isNew)
                _changed();
            return status;
        }

        public Status Barrier()
        {
            _lock.Enter();
            var status = _isReleased ? Status.DeviceRemoved : _cache.Barrier();
            _lock.Exit();
            return status;
        }

        public Status Flush()
        {
            _lock.Enter();
            var status = _isReleased ? Status.DeviceRemoved : _cache.Flush(_now());
            _lock.Exit();
            return status;
        }

        /// <summary>
        /// The disk is to be taken out (#72): writes everything back, and no write can come after that. When it fails, the disk goes on
        /// as before.
        /// </summary>
        public Status Release()
        {
            _lock.Enter();
            var status = _isReleased ? Status.Ok : _cache.Flush(_now());
            _isReleased = status == Status.Ok;
            _lock.Exit();
            return status;
        }

        /// <summary>
        /// Writes everything back once the oldest change is <paramref name="age"/> nanoseconds old; <paramref name="hasChanges"/> says
        /// whether something is left to come back for.
        /// </summary>
        public Status WriteBackIfDue(ulong age, out bool hasChanges)
        {
            _lock.Enter();
            var now = _now();
            var status = _cache.IsDue(now, age) ? _cache.Flush(now) : Status.Ok;
            hasChanges = _cache.HasChanges;
            _lock.Exit();
            return status;
        }

        /// <summary>For a disk that is gone: how many KiB, at most, were not known to be on it.</summary>
        public int UnwrittenKiB()
        {
            _lock.Enter();
            var units = _cache.ChangedUnits;
            _lock.Exit();
            return units * (BlockCache.UnitBytes / 1024);
        }
    }
}
