#nullable enable
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.FileSystemSubsystem
{
    /// <summary>
    /// Keeps the <see cref="MountTable"/> up with the volumes there are (#75): Storage says which, Device finds each a driver and says when
    /// that is ready. One thread looks; what waits for a disk or a driver has a thread for each volume, so a slow one holds up no other.
    /// </summary>
    internal sealed class VolumeFollower
    {
        /// <summary>More are left alone, but for the system's: each takes some of FileSystem's threads.</summary>
        public const int MaxVolumes = 16;

        private const ulong StorageBit = IStorage.VolumesChangedBit;
        private const ulong DeviceBit = 2;
        private const ulong OwnBit = 4;
        private const ulong Milliseconds = 1_000_000;

        // Storage and Device tell of each change; this is for one that was restarted and has forgotten whom to tell.
        private const ulong LookAgainNanoseconds = 5000 * Milliseconds;

        // The name of a volume that went stays taken until its driver has finished with it.
        private const ulong TryAgainNanoseconds = 50 * Milliseconds;

        // Longer than Device gives a driver to finish with a volume.
        private const ulong RemovalNanoseconds = 20_000 * Milliseconds;

        private readonly StorageProxy _storage;
        private readonly DeviceManagerProxy _devices;
        private readonly MountTable _mounts;
        private readonly string _systemId;
        private readonly System.Func<ulong> _time;
        private readonly System.Action _mounted;
        private readonly Notification _changed;
        private readonly Notification _published;
        private readonly List<Followed> _volumes = new List<Followed>();       // the looking thread's
        private Lock _lock = new Lock();                                        // around what follows and each volume's state
        private ulong _lastNumber;
        private bool _isStopping;
        private ulong _refused;

        private VolumeFollower(Endpoint storage, Endpoint devices, MountTable mounts, string systemId, System.Func<ulong> time, System.Action mounted, Notification changed, Notification published)
        {
            _storage = new StorageProxy(storage);
            _devices = new DeviceManagerProxy(devices);
            _mounts = mounts;
            _systemId = systemId;
            _time = time;
            _mounted = mounted;
            _changed = changed;
            _published = published;
        }

        /// <param name="storage">Storage, with the role that opens volumes.</param>
        /// <param name="devices">Device, with FileSystem's role.</param>
        /// <param name="mounts">What this fills.</param>
        /// <param name="systemId">The id of the volume that belongs at <c>/</c> (#77); empty for none.</param>
        /// <param name="time">Nanoseconds since 1970 in UTC, or 0.</param>
        /// <param name="mounted">Called after each volume that is mounted.</param>
        /// <returns>Null when the kernel gives it too little to run.</returns>
        public static VolumeFollower? Start(Endpoint storage, Endpoint devices, MountTable mounts, string systemId, System.Func<ulong> time, System.Action mounted)
        {
            var changed = Notification.Create(out var made);
            var published = Notification.Create(out var madeOther);
            if (made != Status.Ok || madeOther != Status.Ok)
                return null;
            var follower = new VolumeFollower(storage, devices, mounts, systemId, time, mounted, changed, published);
            return Thread.Start(follower.Run) != null && Thread.Start(follower.PassOn) != null ? follower : null;
        }

        /// <summary>Takes every volume away from its driver, which writes out what it has first.</summary>
        public void Stop()
        {
            _lock.Enter();
            _isStopping = true;
            _lock.Exit();
            foreach (var volume in _mounts.All())
            {
                _mounts.Remove(volume);
                volume.Finish(Status.PeerDied);
            }

            if (!RemoveAll())
                Debug.Print("not every driver finished with its volumes");
        }

        private void Run()
        {
            // An earlier FileSystem's: its drivers hold files open for it.
            RemoveAll();
            while (true)
            {
                Watch();
                Status status;
                do
                {
                    var isWaiting = Look();
                    status = _changed.Wait(isWaiting ? TryAgainNanoseconds : LookAgainNanoseconds, out _);
                    if (status == Status.TimedOut && isWaiting)
                        status = Status.Ok;
                }
                while (status == Status.Ok);
                if (status != Status.TimedOut)
                    return;
            }
        }

        // Device signals a bit of its own choice, the same as Storage's.
        private void PassOn()
        {
            while (_published.Wait(out _) == Status.Ok)
                _changed.Signal(DeviceBit);
        }

        private void Watch()
        {
            var signaller = _changed.ForSignalling(out var status);
            if (status == Status.Ok)
            {
                _storage.WatchVolumes(signaller);
                signaller.Close();
            }

            signaller = _published.ForSignalling(out status);
            if (status != Status.Ok)
                return;
            _devices.WatchPublished(signaller);
            signaller.Close();
        }

        private bool RemoveAll()
        {
            var done = Notification.Create(out var status);
            if (status != Status.Ok)
                return false;
            var signaller = done.ForSignalling(out status);
            if (status == Status.Ok)
            {
                status = _devices.RemoveAll(signaller);
                signaller.Close();
            }

            if (status == Status.Ok)
                status = done.Wait(RemovalNanoseconds, out _);
            done.Close();
            return status == Status.Ok;
        }

        // Whether something is to be tried again soon.
        private bool Look()
        {
            var found = new List<Followed>();
            Status status;
            ulong last = 0;
            while ((status = _storage.NextVolume(last, out last, out var name, out var type, out var id, out _, out _, out _, out var blockBytes, out _)) == Status.Ok)
                found.Add(new Followed(last, name, type, id, blockBytes));
            if (status != Status.NotFound)
                return true;                                // Storage is restarting: nothing is known

            var publications = new List<Publication>();
            last = 0;
            while ((status = _devices.NextPublished(last, out var name, out last, out var node, out _)) == Status.Ok)
                publications.Add(new Publication(name, last, node));
            if (status != Status.NotFound)
                return true;

            // First what went, so that names are free again.
            for (var i = _volumes.Count - 1; i >= 0; i--)
            {
                if (found.Exists(volume => volume.Number == _volumes[i].Number))
                    continue;
                Leave(_volumes[i]);
                _volumes.RemoveAt(i);
            }

            foreach (var volume in found)
            {
                if (_volumes.Exists(known => known.Number == volume.Number))
                    continue;
                // The first that has the id is the system's for as long as it stays, so that a copy which comes later cannot take its place.
                volume.IsSystem = _systemId.Length != 0 && volume.Id == _systemId && !_volumes.Exists(known => known.IsSystem);
                if (_volumes.Count >= MaxVolumes && !volume.IsSystem)
                {
                    if (volume.Number > _refused)
                        Debug.Print("no room for " + volume.Name + ": there are " + MaxVolumes + " volumes");
                    _refused = volume.Number > _refused ? volume.Number : _refused;
                    continue;
                }

                _volumes.Add(volume);
            }

            var isWaiting = false;
            foreach (var volume in _volumes)
                isWaiting |= Advance(volume, publications);
            return isWaiting;
        }

        // The next step for a volume that is there; whether to look again soon.
        private bool Advance(Followed volume, List<Publication> publications)
        {
            _lock.Enter();
            var isIdle = !volume.IsBusy && !_isStopping;
            var step = volume.Step;
            var node = volume.Node;
            var publication = volume.Publication;
            _lock.Exit();
            if (!isIdle)
                return false;                               // it signals when it is done
            if (step == FollowStep.Found)
                return !Begin(volume, () => Report(volume));
            if (step == FollowStep.Useless)
                return false;
            var now = publications.Find(each => each.Node == node);
            if (now != null && now.Number == publication)
                return false;
            // Its driver died, or was taken away; or it is there for the first time, or again.
            Unmount(volume, Status.PeerDied);
            // A new Device has none of the old one's nodes (#161). A disk's volumes come again by themselves; one that never left has to be
            // reported again.
            if (now == null && _devices.HasNode(node) == Status.NotFound)
            {
                _lock.Enter();
                volume.Node = 0;
                volume.Step = FollowStep.Found;
                _lock.Exit();
                return true;
            }

            return now != null && !Begin(volume, () => Mount(volume, now));
        }

        private bool Begin(Followed volume, System.Action work)
        {
            _lock.Enter();
            volume.IsBusy = true;
            _lock.Exit();
            var isStarted = Thread.Start(() =>
            {
                work();
                _lock.Enter();
                volume.IsBusy = false;
                var isGone = volume.IsGone;
                _lock.Exit();
                if (isGone)
                    Leave(volume);
                _changed.Signal(OwnBit);
            }) != null;
            if (isStarted)
                return true;
            _lock.Enter();
            volume.IsBusy = false;
            _lock.Exit();
            return false;
        }

        // The volume has gone, with whatever is left of it. When something is being done for it, that comes back here.
        private void Leave(Followed volume)
        {
            Unmount(volume, Status.DeviceRemoved);
            _lock.Enter();
            volume.IsGone = true;
            var node = volume.IsBusy ? 0 : volume.Node;
            if (!volume.IsBusy)
                volume.Node = 0;
            _lock.Exit();
            if (node != 0)
                _devices.RemoveNode(node, surprise: true);
        }

        private void Unmount(Followed volume, Status reason)
        {
            _lock.Enter();
            var mounted = volume.Mounted;
            volume.Mounted = null;
            volume.Publication = 0;
            _lock.Exit();
            if (mounted == null)
                return;
            _mounts.Remove(mounted);
            mounted.Finish(reason);
            Debug.Print(FilePath.Join(mounted.Path) + (reason == Status.DeviceRemoved ? " is gone" : " has lost its driver"));
        }

        // Looks at what is on it, and has Device find it a driver.
        private void Report(Followed volume)
        {
            var status = _storage.OpenVolume(volume.Name, out var session);
            if (status != Status.Ok)
            {
                // It went again, and that is told as well; until then it is listed, and is tried again.
                Thread.Sleep(TryAgainNanoseconds / Milliseconds);
                return;
            }

            var start = new byte[VolumeFormat.Bytes];
            status = ReadStart(new BlockDeviceProxy(session), volume.BlockBytes, start);
            var isLost = false;
            var keys = status == Status.Ok ? VolumeFormat.Keys(start, volume.Type) : string.Empty;
            ulong node = 0;
            if (status != Status.Ok || keys.Length == 0)
            {
                Debug.Print(volume.Name + (status == Status.Ok ? " has nothing on it that is known" : " cannot be read: " + ((ulong)status).ToString()));
            }
            else
            {
                status = _devices.ReportChild(0, keys + "volume:" + volume.Name, out node);
                if (status == Status.Ok)
                    status = _devices.AddResource(node, new Capability(session.Handle), ResourceKind.Volume, 0);
                if (status == Status.Ok)
                    status = _devices.CommitChild(node);
                // Device was restarted meanwhile.
                isLost = status == Status.PeerDied || (status != Status.Ok && node != 0 && _devices.HasNode(node) == Status.NotFound);
                if (status != Status.Ok && status != Status.AlreadyExists && !isLost)
                    Debug.Print("Device does not take " + volume.Name + ": " + ((ulong)status).ToString());
            }

            session.Close();
            if (status == Status.AlreadyExists || isLost)
            {
                // The one before it has not quite gone, or Device knows nothing of it; it stays as it was found, and is tried again.
                Thread.Sleep(TryAgainNanoseconds / Milliseconds);
                return;
            }

            _lock.Enter();
            volume.Node = node;
            volume.Step = status == Status.Ok && node != 0 ? FollowStep.Reported : FollowStep.Useless;
            _lock.Exit();
        }

        private static Status ReadStart(BlockDeviceProxy volume, uint blockBytes, byte[] start)
        {
            var buffer = PageBuffer.Allocate(1, out var status);
            if (buffer == null)
                return status;
            if (blockBytes == 0 || blockBytes > PageBuffer.PageBytes)
            {
                buffer.Close();
                return Status.InvalidArgument;
            }

            var count = blockBytes < VolumeFormat.Bytes ? VolumeFormat.Bytes / blockBytes : 1;
            var memory = buffer.Detach();
            status = volume.Read(0, count, memory, out var filled);
            // It never left when Storage could not pay for it.
            memory = filled.IsValid ? filled : memory;
            var pages = PageBuffer.Open(memory, out var opened);
            if (pages == null)
            {
                memory.Close();
                return status == Status.Ok ? opened : status;
            }

            if (status == Status.Ok)
                status = pages.Read(0, start);
            pages.Close();
            return status;
        }

        private void Mount(Followed volume, Publication publication)
        {
            var status = _devices.OpenSession(publication.Name, out var session);
            if (status != Status.Ok)
                return;                                     // it went again, and that is told as well
            var path = new string[volume.IsSystem ? 0 : 2];
            if (!volume.IsSystem)
            {
                path[0] = MountTable.VolumesDirectory;
                path[1] = volume.Name;
            }

            var mounted = new MountedVolume(TakeNumber(), path, session);
            status = mounted.Describe();
            if (status == Status.Ok && volume.IsSystem)
                SystemLayout.Make(mounted, _time());        // which says what it could not do
            _lock.Enter();
            // Once for each publication, also when it does not work.
            volume.Publication = publication.Number;
            var isWanted = status == Status.Ok && !volume.IsGone && !_isStopping;
            if (isWanted)
                volume.Mounted = mounted;
            _lock.Exit();
            if (status != Status.Ok)
                Debug.Print(volume.Name + " cannot be mounted: " + ((ulong)status).ToString());
            if (!isWanted || !_mounts.Add(mounted))
            {
                mounted.Finish(Status.DeviceRemoved);
                return;
            }

            Debug.Print(volume.Name + " is mounted at " + FilePath.Join(path) + ", " + mounted.Format + (mounted.Label.Length == 0 ? string.Empty : " '" + mounted.Label + "'")
                + (mounted.IsReadOnly ? ", read-only" : string.Empty));
            _mounted();
        }

        // The time, so that a restarted FileSystem goes on from there.
        private ulong TakeNumber()
        {
            _lock.Enter();
            var now = Clock.MonotonicNanoseconds;
            _lastNumber = now > _lastNumber ? now : _lastNumber + 1;
            var number = _lastNumber;
            _lock.Exit();
            return number;
        }

        private enum FollowStep
        {
            /// <summary>Nobody has looked at it yet.</summary>
            Found,

            /// <summary>Device has it.</summary>
            Reported,

            /// <summary>Nothing can be done with it.</summary>
            Useless,
        }

        /// <summary>A volume of Storage's.</summary>
        private sealed class Followed
        {
            public Followed(ulong number, string name, string type, string id, uint blockBytes)
            {
                Number = number;
                Name = name;
                Type = type;
                Id = id;
                BlockBytes = blockBytes;
            }

            /// <summary>Storage's, which tells it from another of the same name.</summary>
            public ulong Number { get; }

            public string Name { get; }

            public string Type { get; }

            /// <summary>The partition's own, as the disk says it.</summary>
            public string Id { get; }

            public uint BlockBytes { get; }

            /// <summary>It belongs at <c>/</c> (#77).</summary>
            public bool IsSystem { get; set; }

            public FollowStep Step { get; set; }

            /// <summary>Something is being done for it, on a thread of its own.</summary>
            public bool IsBusy { get; set; }

            public bool IsGone { get; set; }

            /// <summary>Device's number for it; 0 before it has one.</summary>
            public ulong Node { get; set; }

            /// <summary>The publication it was mounted from, or could not be; 0 for none.</summary>
            public ulong Publication { get; set; }

            public MountedVolume? Mounted { get; set; }
        }

        /// <summary>A volume that a driver has ready.</summary>
        private sealed class Publication
        {
            public Publication(string name, ulong number, ulong node)
            {
                Name = name;
                Number = number;
                Node = node;
            }

            public string Name { get; }

            public ulong Number { get; }

            public ulong Node { get; }
        }
    }
}
