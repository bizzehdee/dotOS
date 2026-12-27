#nullable enable
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.StorageSubsystem
{
    /// <summary>
    /// One disk (#71): a thread of its own opens it, reads its partition table and then serves its volumes, so a slow disk holds up
    /// no other.
    /// </summary>
    internal sealed class DiskService
    {
        private const int CacheUnits = 512;                 // 2 MiB, of which half can be changes

        private readonly System.Func<Opened> _open;
        private readonly System.Func<int, ulong> _takeNumbers;
        private readonly System.Action _volumesChanged;
        private readonly System.Action _hasChanges;
        private readonly List<Volume> _volumes = new List<Volume>();
        private Lock _lock = new Lock();                    // around what follows
        private Endpoint _endpoint;
        private CachedDisk? _disk;
        private bool _isGone;

        private DiskService(string name, ulong publication, System.Func<Opened> open, System.Func<int, ulong> takeNumbers, System.Action volumesChanged,
            System.Action hasChanges)
        {
            Name = name;
            Publication = publication;
            _open = open;
            _takeNumbers = takeNumbers;
            _volumesChanged = volumesChanged;
            _hasChanges = hasChanges;
        }

        public string Name { get; }

        /// <summary>Which of the disk's publications this is (<see cref="IDeviceManager.NextPublished"/>).</summary>
        public ulong Publication { get; }

        /// <summary>It has no driver, so nobody publishes it.</summary>
        public bool IsInMemory => Publication == 0;

        /// <summary>The number of its first volume (<see cref="IStorage.NextVolume"/>); the others follow. Known before any is given.</summary>
        public ulong FirstNumber { get; private set; }

        /// <summary>Takes <paramref name="session"/> over; null when there is no thread for it.</summary>
        public static DiskService? Start(string name, ulong publication, Endpoint session, System.Func<int, ulong> takeNumbers, System.Action volumesChanged,
            System.Action hasChanges)
        {
            var service = new DiskService(name, publication, () => new Opened(DriverDisk.Open(session, out var link), link), takeNumbers, volumesChanged, hasChanges);
            if (Thread.Start(service.Run) != null)
                return service;
            session.Close();
            return null;
        }

        /// <summary>One in memory (#76), with one volume and no driver. Takes <paramref name="memory"/> over; null when there is no thread for it.</summary>
        public static DiskService? Start(string name, PageBuffer memory, System.Func<int, ulong> takeNumbers, System.Action volumesChanged)
        {
            var service = new DiskService(name, 0, () => new Opened(Status.Ok, new MemoryDisk(memory)), takeNumbers, volumesChanged, () => { });
            return Thread.Start(service.Run) != null ? service : null;
        }

        /// <summary>The <paramref name="index"/>th volume, once the disk is read; null past the last.</summary>
        public Volume? VolumeAt(int index)
        {
            _lock.Enter();
            var volume = _disk != null && !_isGone && index < _volumes.Count ? _volumes[index] : null;
            _lock.Exit();
            return volume;
        }

        /// <summary>How many volumes sessions can be had to.</summary>
        public int VolumeCount
        {
            get
            {
                _lock.Enter();
                var count = _disk != null && !_isGone ? _volumes.Count : 0;
                _lock.Exit();
                return count;
            }
        }

        public uint BlockBytes => _disk?.BlockBytes ?? 0;

        public bool IsReadOnly => _disk == null || _disk.IsReadOnly;

        public string NameOf(Volume volume) => Name + ".p" + volume.Number;

        /// <summary>A session to the volume at <paramref name="index"/>, for a reply; one that FileSystem can lend its driver through Device (#75).</summary>
        public Endpoint Open(int index, out Status status)
        {
            _lock.Enter();
            status = _isGone ? Status.DeviceRemoved : Status.Ok;
            var session = _isGone ? default : _endpoint.ForLending(VolumeRequests.BadgeFor(index), out status);
            _lock.Exit();
            return session;
        }

        public Status Flush() => _disk?.Flush() ?? Status.Ok;

        /// <summary>Whether Device was, or is about to be, told that the disk can be taken out, or why it cannot (#72).</summary>
        public bool IsLeaving { get; set; }

        /// <summary>See <see cref="CachedDisk.Release"/>; a disk that is still being read has nothing to write.</summary>
        public Status Release() => _disk?.Release() ?? Status.Ok;

        /// <summary>Whether it has changes left to come back for.</summary>
        public bool WriteBackIfDue(ulong age)
        {
            var disk = _disk;
            if (disk == null || _isGone)
                return false;
            var status = disk.WriteBackIfDue(age, out var hasChanges);
            if (status == Status.DeviceRemoved)
                return false;                               // Device says so too, soon
            if (status != Status.Ok)
                Debug.Print(Name + " could not write changes back: " + ((ulong)status).ToString());
            return hasChanges;
        }

        /// <summary>The disk or its driver is gone: its volumes go, every session with them, and what was not written is lost.</summary>
        public void End()
        {
            _lock.Enter();
            _isGone = true;
            var endpoint = _endpoint;
            _endpoint = default;
            _lock.Exit();
            var lost = _disk?.UnwrittenKiB() ?? 0;
            Debug.Print(lost == 0 ? Name + " is gone" : Name + " is gone, and up to " + lost + " KiB that were not written to it are lost");
            if (!endpoint.IsValid)
                return;
            endpoint.Shut(Status.DeviceRemoved);
            endpoint.Close();
        }

        private void Run()
        {
            var opened = _open();
            var link = opened.Link;
            var status = opened.Status;
            if (status == Status.Ok)
            {
                var scheme = PartitionScheme.WholeDisk;
                if (IsInMemory)
                    _volumes.Add(new Volume(0, 0, link!.Blocks, string.Empty, string.Empty, string.Empty, true));
                else
                    status = PartitionTable.Read(link!, _volumes, out scheme);
                if (status == Status.Ok)
                    status = Serve(link!, scheme);
                link!.Close();
            }

            if (status != Status.Ok && !_isGone)
                Debug.Print(Name + " cannot be used: " + ((ulong)status).ToString());
        }

        // Until the endpoint is shut.
        private Status Serve(IDiskLink link, PartitionScheme scheme)
        {
            Describe(scheme);
            if (_volumes.Count == 0)
                return Status.Ok;
            var endpoint = Endpoint.Create(out var status);
            if (status != Status.Ok)
                return status;
            var disk = new CachedDisk(link, CacheUnits, () => Clock.MonotonicNanoseconds, _hasChanges);
            FirstNumber = _takeNumbers(_volumes.Count);
            _lock.Enter();
            var isGone = _isGone;
            if (!isGone)
            {
                _endpoint = endpoint;
                _disk = disk;
            }

            _lock.Exit();
            if (isGone)
            {
                endpoint.Close();
                return Status.Ok;
            }

            _volumesChanged();
            IpcServer.Serve(endpoint, new BlockDeviceDispatcher(new VolumeRequests(disk, _volumes)));
            return Status.Ok;
        }

        private void Describe(PartitionScheme scheme)
        {
            Debug.Print(Name + (scheme switch
            {
                PartitionScheme.Gpt => " has a GPT",
                PartitionScheme.GptBackup => " has a damaged GPT; using the copy at its end",
                PartitionScheme.Mbr => " has an MBR partition table",
                PartitionScheme.WholeDisk => " has a filesystem and no partition table",
                PartitionScheme.Damaged => " has a partition table that contradicts itself; not using it",
                _ => " has no partition table",
            }));
            foreach (var volume in _volumes)
            {
                Debug.Print(NameOf(volume) + ": " + volume.Blocks + " blocks at " + volume.FirstBlock + (volume.Type.Length == 0 ? string.Empty : ", type " + volume.Type)
                    + (volume.Label.Length == 0 ? string.Empty : ", '" + volume.Label + "'") + (volume.IsReadOnly ? ", read-only" : string.Empty));
            }
        }

        private readonly struct Opened
        {
            public readonly Status Status;
            public readonly IDiskLink? Link;

            public Opened(Status status, IDiskLink? link)
            {
                Status = status;
                Link = link;
            }
        }
    }
}
