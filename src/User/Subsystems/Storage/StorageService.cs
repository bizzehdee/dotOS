#nullable enable
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.StorageSubsystem
{
    /// <summary>
    /// <see cref="IStorage"/> (#71): the disks there are, which one thread keeps up with through Device, and another that writes their
    /// changes back when they get old.
    /// </summary>
    internal sealed class StorageService : IStorage
    {
        private const int MaxDisks = 16;
        private const int MaxWatchers = 8;
        private const ulong ChangesBit = 2;
        private const ulong UnknownBit = 1UL << 63;        // on _disksChanged: Device does not know a disk that is here
        private const ulong ConfigBit = 1;                  // Config's own choice
        private const ulong NanosecondsPerSecond = 1_000_000_000;

        // Device tells of each change; this is for a Device that was restarted and has forgotten who to tell.
        private const ulong LookAgainNanoseconds = 5 * NanosecondsPerSecond;

        // Less than Device waits for Storage, which has to write its cache out after this.
        private const ulong LetGoNanoseconds = 25 * NanosecondsPerSecond;
        private const ulong DefaultSeconds = 5;
        private const ulong MostSeconds = 3600;

        private readonly DeviceManagerProxy _devices;
        private readonly ConfigProxy? _config;
        private readonly List<DiskService> _disks = new List<DiskService>();
        private readonly List<Watcher> _watchers = new List<Watcher>();
        private readonly LeavingDisks _leaving = new LeavingDisks();
        private readonly Notification _disksChanged;
        private readonly Notification _work;
        private Lock _lock = new Lock();                    // around the lists and the numbers
        private ulong _lastNumber;
        private ulong _refused;                             // the publication of the last disk there was no room for

        private StorageService(DeviceManagerProxy devices, ConfigProxy? config, Notification disksChanged, Notification work)
        {
            _devices = devices;
            _config = config;
            _disksChanged = disksChanged;
            _work = work;
        }

        /// <summary>Null when the kernel gives it too little to run.</summary>
        public static StorageService? Start(Endpoint devices, Endpoint config)
        {
            var disksChanged = Notification.Create(out var madeDisks);
            var work = Notification.Create(out var madeWork);
            if (madeDisks != Status.Ok || madeWork != Status.Ok)
                return null;
            var service = new StorageService(new DeviceManagerProxy(devices), config.IsValid ? new ConfigProxy(config) : null, disksChanged, work);
            return Thread.Start(service.FollowDisks) != null && Thread.Start(service.WriteBack) != null ? service : null;
        }

        public Status NextVolume(ulong after, out ulong number, out string name, out string type, out string id, out string label, out ulong firstBlock,
            out ulong blocks, out uint blockBytes, out bool isReadOnly)
        {
            name = type = id = label = string.Empty;
            number = firstBlock = blocks = 0;
            blockBytes = 0;
            isReadOnly = false;
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Storage | ServiceRoles.Admin))
                return Status.MissingRights;
            foreach (var disk in Disks())
            {
                for (var i = 0; disk.VolumeAt(i) is { } volume; i++)
                {
                    var own = disk.FirstNumber + (ulong)i;
                    if (own <= after || (number != 0 && own > number))
                        continue;
                    number = own;
                    name = disk.NameOf(volume);
                    type = volume.Type;
                    id = volume.Id;
                    label = volume.Label;
                    firstBlock = volume.FirstBlock;
                    blocks = volume.Blocks;
                    blockBytes = disk.BlockBytes;
                    isReadOnly = volume.IsReadOnly || disk.IsReadOnly;
                }
            }

            return number == 0 ? Status.NotFound : Status.Ok;
        }

        public Status OpenVolume(string name, out Endpoint session)
        {
            session = default;
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Storage))
                return Status.MissingRights;
            foreach (var disk in Disks())
            {
                for (var i = 0; disk.VolumeAt(i) is { } volume; i++)
                {
                    if (disk.NameOf(volume) != name)
                        continue;
                    if (!IsPublished(disk))
                    {
                        // Its driver has gone and nobody said so: Device was restarted (#164). The cache would still answer.
                        _disksChanged.Signal(UnknownBit);
                        return Status.DeviceRemoved;
                    }

                    session = disk.Open(i, out var status);
                    if (status == Status.Ok)
                        IpcServer.ReleaseAfterReply(session.Handle);
                    return status;
                }
            }

            return Status.NotFound;
        }

        public Status WatchVolumes(Notification changed)
        {
            var badge = IpcServer.CallerBadge;
            var status = Status.MissingRights;
            if (ServiceRoles.Has(badge, ServiceRoles.Storage | ServiceRoles.Admin))
            {
                _lock.Enter();
                var index = _watchers.FindIndex(watcher => watcher.Badge == badge);
                status = index < 0 && _watchers.Count == MaxWatchers ? Status.QuotaExceeded : Status.Ok;
                if (status == Status.Ok)
                {
                    if (index >= 0)
                    {
                        _watchers[index].Changed.Close();
                        _watchers.RemoveAt(index);
                    }

                    _watchers.Add(new Watcher(badge, changed));
                    changed.Signal(IStorage.VolumesChangedBit);
                }

                _lock.Exit();
            }

            if (status != Status.Ok)
                changed.Close();
            return status;
        }

        public Status UseInitrd(MemoryObject archive)
        {
            if (IpcServer.CallerBadge != IStorage.InitBadge)
            {
                archive.Close();
                return Status.MissingRights;
            }

            foreach (var each in Disks())
            {
                if (!each.IsInMemory)
                    continue;
                archive.Close();
                return Status.AlreadyExists;
            }

            var pages = PageBuffer.Open(archive, out var status);
            if (pages == null)
            {
                archive.Close();
                return status;
            }

            var disk = DiskService.Start(IStorage.InitrdDisk, pages, TakeNumbers, TellWatchers);
            if (disk == null)
            {
                pages.Close();
                return Status.QuotaExceeded;
            }

            _lock.Enter();
            _disks.Add(disk);
            _lock.Exit();
            return Status.Ok;
        }

        public Status NextLeaving(ulong after, out ulong asking, out ulong firstVolume, out uint volumes)
        {
            asking = firstVolume = 0;
            volumes = 0;
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Storage))
                return Status.MissingRights;
            return _leaving.Next(after, out asking, out firstVolume, out volumes) ? Status.Ok : Status.NotFound;
        }

        public Status ReleaseVolumes(ulong asking, Status status) =>
            ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Storage) ? _leaving.Answer(asking, status) : Status.MissingRights;

        /// <summary>Storage is stopping: everything that was written goes to its disk.</summary>
        public void FlushAll()
        {
            foreach (var disk in Disks())
            {
                var status = disk.Flush();
                if (status != Status.Ok)
                    Debug.Print(disk.Name + " could not be flushed: " + ((ulong)status).ToString());
            }
        }

        private void FollowDisks()
        {
            while (true)
            {
                var signaller = _disksChanged.ForSignalling(out var status);
                if (status == Status.Ok)
                {
                    _devices.WatchPublished(signaller);
                    signaller.Close();
                }

                // Asking to be told signals at once, so a wait that ends leads to one look. A new Device has to be asked first.
                while (_disksChanged.Wait(LookAgainNanoseconds, out var bits) == Status.Ok && (bits & UnknownBit) == 0)
                    Look();
            }
        }

        private void Look()
        {
            var names = new List<string>();
            var publications = new List<ulong>();
            var leaving = new List<bool>();
            Status status;
            ulong last = 0;
            while ((status = _devices.NextPublished(last, out var name, out var publication, out _, out var isLeaving)) == Status.Ok)
            {
                last = publication;
                names.Add(name);
                publications.Add(publication);
                leaving.Add(isLeaving);
            }

            if (status != Status.NotFound)
                return;                                     // Device is restarting: nothing is known
            foreach (var disk in Disks())
            {
                if (!disk.IsInMemory && !publications.Contains(disk.Publication))
                    Remove(disk);
            }

            for (var i = 0; i < names.Count; i++)
            {
                var disk = Find(publications[i]);
                if (!leaving[i])
                {
                    if (disk == null)
                        Add(names[i], publications[i]);
                    else
                        disk.IsLeaving = false;
                }
                else if (disk == null)
                {
                    _devices.ReleaseBlockDevice(publications[i], Status.Ok);
                }
                else if (!disk.IsLeaving)
                {
                    // Writing it out can take long, and other disks come and go meanwhile.
                    disk.IsLeaving = true;
                    if (Thread.Start(() => Release(disk)) == null)
                        Release(disk);
                }
            }
        }

        private void Release(DiskService disk)
        {
            ulong asking = 0;
            var status = Status.Ok;
            if (disk.VolumeCount != 0 && HasUser())
            {
                asking = TakeNumbers(1);
                status = _leaving.Begin(asking, disk.FirstNumber, (uint)disk.VolumeCount);
                if (status == Status.Ok)
                {
                    TellWatchers();
                    status = _leaving.Wait(asking, LetGoNanoseconds);
                }

                if (status != Status.Ok && status != Status.DeviceRemoved)
                    Debug.Print(disk.Name + " cannot be taken out, as its volumes are still in use: " + ((ulong)status).ToString());
            }

            if (status == Status.Ok)
            {
                status = disk.Release();
                if (status == Status.Ok)
                    Remove(disk);
                else
                    Debug.Print(disk.Name + " cannot be taken out, as it could not be flushed: " + ((ulong)status).ToString());
            }

            if (asking != 0)
            {
                _leaving.End(asking);
                TellWatchers();                             // who let go may have its volumes again when it stays
            }

            _devices.ReleaseBlockDevice(disk.Publication, status);
        }

        // Whether somebody who opens volumes follows them; a restarted one asks again.
        private bool HasUser()
        {
            _lock.Enter();
            var found = _watchers.Exists(watcher => ServiceRoles.Has(watcher.Badge, ServiceRoles.Storage));
            _lock.Exit();
            return found;
        }

        // Once, whether it went by itself or was let go.
        private void Remove(DiskService disk)
        {
            _lock.Enter();
            var wasThere = _disks.Remove(disk);
            _lock.Exit();
            if (!wasThere)
                return;
            disk.End();
            _leaving.Abandon(disk.FirstNumber);
            TellWatchers();
        }

        private void Add(string name, ulong publication)
        {
            if (Disks().Length == MaxDisks)
            {
                if (_refused != publication)
                    Debug.Print("no room for " + name + ": there are " + MaxDisks + " disks");
                _refused = publication;
                return;
            }

            if (_devices.OpenSession(name, out var session) != Status.Ok)
                return;                                     // it went again, and that is told as well
            var disk = DiskService.Start(name, publication, session, TakeNumbers, TellWatchers, () => _work.Signal(ChangesBit));
            if (disk == null)
            {
                Debug.Print("no thread for " + name);
                return;
            }

            _lock.Enter();
            _disks.Add(disk);
            _lock.Exit();
        }

        private bool IsPublished(DiskService disk) => disk.IsInMemory
            || (_devices.NextPublished(disk.Publication - 1, out _, out var publication, out _, out _) == Status.Ok && publication == disk.Publication);

        private DiskService? Find(ulong publication)
        {
            foreach (var disk in Disks())
            {
                if (disk.Publication == publication)
                    return disk;
            }

            return null;
        }

        // Sleeps while no disk has changes, and then looks each second.
        private void WriteBack()
        {
            var changed = _work.ForSignalling(out _);
            _config?.Watch(changed);
            changed.Close();
            var age = ReadAge();
            var hasChanges = false;
            while (true)
            {
                var status = _work.Wait(hasChanges ? NanosecondsPerSecond : 0, out var bits);
                if (status != Status.Ok && status != Status.TimedOut)
                    return;
                if (status == Status.Ok && (bits & ConfigBit) != 0)
                    age = ReadAge();
                hasChanges = false;
                foreach (var disk in Disks())
                    hasChanges |= disk.WriteBackIfDue(age);
            }
        }

        private ulong ReadAge()
        {
            var seconds = DefaultSeconds;
            if (_config != null && _config.Get("write-back-seconds", out var text) == Status.Ok && ulong.TryParse(text, out var given) && given is > 0 and <= MostSeconds)
                seconds = given;
            return seconds * NanosecondsPerSecond;
        }

        // Numbers for a disk's volumes, all greater than any before; the time, so that a restarted Storage goes on from there.
        private ulong TakeNumbers(int count)
        {
            _lock.Enter();
            var now = Clock.MonotonicNanoseconds;
            var first = now > _lastNumber ? now : _lastNumber + 1;
            _lastNumber = first + (ulong)count;
            _lock.Exit();
            return first;
        }

        private void TellWatchers()
        {
            _lock.Enter();
            foreach (var watcher in _watchers)
                watcher.Changed.Signal(IStorage.VolumesChangedBit);
            _lock.Exit();
        }

        private DiskService[] Disks()
        {
            _lock.Enter();
            var disks = _disks.ToArray();
            _lock.Exit();
            return disks;
        }

        private sealed class Watcher
        {
            public Watcher(ulong badge, Notification changed)
            {
                Badge = badge;
                Changed = changed;
            }

            public ulong Badge { get; }

            public Notification Changed { get; }
        }
    }
}
