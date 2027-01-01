#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.FileSystemSubsystem
{
    /// <summary>
    /// <see cref="IFileSystem"/> (#75), for any number of threads. The caller's badge says which file or directory it has; a path is followed
    /// from there one name at a time, so it cannot lead anywhere else.
    /// </summary>
    internal sealed class FileRequests : IFileSystem
    {
        // Of ReadDirectory's positions: past what the volume has, among what is mounted in the directory.
        private const ulong MountedBit = 1UL << 63;

        private readonly MountTable _mounts;
        private readonly SessionTable _sessions;
        private readonly Mint _mint;
        private readonly Mint _mintToShare;
        private readonly Func<ulong> _time;

        /// <summary>A capability to FileSystem with this badge, to be sent in a reply.</summary>
        internal delegate Endpoint Mint(ulong badge, out Status status);

        /// <param name="mounts">Where the volumes are.</param>
        /// <param name="sessions">What is open.</param>
        /// <param name="mint">Makes a session's capability.</param>
        /// <param name="mintToShare">The same, for a holder that gives a copy to a program and ends the session itself.</param>
        /// <param name="time">Nanoseconds since 1970 in UTC, or 0.</param>
        public FileRequests(MountTable mounts, SessionTable sessions, Mint mint, Mint mintToShare, Func<ulong> time)
        {
            _mounts = mounts;
            _sessions = sessions;
            _mint = mint;
            _mintToShare = mintToShare;
            _time = time;
        }

        public Status Open(string path, FileRights rights, FileCreation creation, out Endpoint session, out bool isDirectory)
        {
            session = default;
            isDirectory = false;
            var status = Enter(FileRights.None, out var from);
            if (status != Status.Ok)
                return status;
            if (rights == FileRights.None || (rights & ~AllRights) != 0 || creation > FileCreation.IfMissing)
                status = Status.InvalidArgument;
            else if (!Allows(from!.Rights, NeededFor(rights, creation)) || (from.Rights == FileRights.List && from.Names == null && path.Length != 0))
                status = Status.MissingRights;
            else
                status = OpenFrom(from, path, rights, creation, out session, out isDirectory);
            _sessions.Leave(from!);
            return status;
        }

        public Status OpenNames(string first, FileRights firstRights, string second, FileRights secondRights, out Endpoint session)
        {
            session = default;
            var status = Enter(FileRights.None, out var from);
            if (status != Status.Ok)
                return status;
            if (firstRights == FileRights.None || ((firstRights | secondRights) & ~AllRights) != 0)
                status = Status.InvalidArgument;
            else if (!SessionTable.IsRoot(from!) || !Allows(from!.Rights, firstRights | secondRights))
                status = Status.MissingRights;
            var opened = status == Status.Ok ? _sessions.Add(from!, firstRights | secondRights) : null;
            if (opened != null)
            {
                var one = new NamedPath(IFileSystem.FirstName, first, firstRights);
                opened.Names = secondRights == FileRights.None ? new[] { one } : new[] { one, new NamedPath(IFileSystem.SecondName, second, secondRights) };
                session = _mintToShare(opened.Badge, out status);
                if (status == Status.Ok)
                    IpcServer.ReleaseAfterReply(session.Handle);
                else
                    _sessions.Close(opened);
                _sessions.Leave(opened);
            }

            _sessions.Leave(from!);
            return opened == null && status == Status.Ok ? Status.QuotaExceeded : status;
        }

        public Status NamedPath(string name, out string path)
        {
            path = string.Empty;
            var status = Enter(FileRights.None, out var from);
            if (status != Status.Ok)
                return status;
            var named = Named(from!, name);
            _sessions.Leave(from!);
            path = named?.Path ?? string.Empty;
            return named == null ? Status.NotFound : Status.Ok;
        }

        public Status MakeDirectory(string path) => InParent(path, (volume, parent, name) =>
        {
            var status = volume.Driver.Create(parent, name, true, _time(), out var node);
            if (status == Status.Ok)
                volume.Release(node);
            return status;
        }, forCreation: true);

        public Status Remove(string path) => InParent(path, (volume, parent, name) => volume.Driver.Remove(parent, name), forCreation: false);

        public Status Rename(string path, string newPath) => WithBoth(path, newPath, Rename);

        public Status Exchange(string path, string otherPath) => WithBoth(path, otherPath, Exchange);

        private Status WithBoth(string path, string newPath, Func<Place, Place, Status> action)
        {
            var status = Enter(FileRights.Write, out var from);
            if (status != Status.Ok)
                return status;
            status = Locate(from!, path, FileRights.Write, out var old);
            Place place = default;
            if (status == Status.Ok)
                status = Locate(from!, newPath, FileRights.Write, out place);
            if (status == Status.Ok)
                status = MayChange(from!, old);
            if (status == Status.Ok)
                status = MayChange(from!, place);
            if (status == Status.Ok)
                status = action(old, place);
            _sessions.Leave(from!);
            return status;
        }

        public Status Stat(string path, out bool isDirectory, out ulong length, out ulong created, out ulong modified)
        {
            isDirectory = false;
            length = created = modified = 0;
            var status = Enter(FileRights.None, out var from);
            if (status != Status.Ok)
                return status;
            // Whoever may do anything with a name may know what is there.
            Place place = default;
            status = from!.Names != null || Allows(from.Rights, path.Length == 0 ? FileRights.List : FileRights.Read) ? Locate(from, path, FileRights.None, out place) : Status.MissingRights;
            if (status == Status.Ok && place.Volume == null)
            {
                isDirectory = true;
            }
            else if (status == Status.Ok && (status = place.Volume!.TryEnter()) == Status.Ok)
            {
                status = Follow(place, place.Names.Length, out var node);
                if (status == Status.Ok)
                {
                    status = place.Volume.Driver.GetAttributes(node, out isDirectory, out length, out created, out modified);
                    LetGo(place, node);
                }

                place.Volume.Exit();
            }

            _sessions.Leave(from!);
            return status;
        }

        public Status ReadDirectory(ulong position, out ulong next, out string name, out bool isDirectory, out ulong length, out ulong modified)
        {
            next = length = modified = 0;
            name = string.Empty;
            isDirectory = false;
            var status = Enter(FileRights.List, out var from);
            if (status != Status.Ok)
                return status;
            Place place = default;
            status = from!.IsDirectory ? Locate(from, string.Empty, FileRights.List, out place) : Status.WrongType;
            if (status == Status.Ok)
                status = ReadDirectory(place, HidesTheSystems(from), position, out next, out name, out isDirectory, out length, out modified);
            _sessions.Leave(from);
            return status;
        }

        public Status Read(ulong offset, uint count, MemoryObject buffer, out MemoryObject filled, out uint read)
        {
            uint got = 0;
            var status = Move(FileRights.Read, count, buffer, out filled, (Session file, out MemoryObject returned) =>
                file.Volume!.Driver.Read(file.Node, offset, count, buffer, out returned, out got));
            read = status == Status.Ok && got <= count ? got : 0;
            return status == Status.Ok && got > count ? Status.DeviceError : status;
        }

        public Status Write(ulong offset, uint count, MemoryObject buffer, out MemoryObject returned, out ulong writtenAt)
        {
            ulong at = 0;
            var time = _time();
            var status = Move(FileRights.Write, count, buffer, out returned, (Session file, out MemoryObject back) =>
                file.Volume!.Driver.Write(file.Node, offset, count, buffer, time, out back, out at));
            writtenAt = status == Status.Ok ? at : 0;
            return status;
        }

        public Status SetLength(ulong length) => OnFile(FileRights.Write, file => file.Volume!.Driver.SetLength(file.Node, length, _time()));

        public Status Flush()
        {
            var status = Enter(FileRights.None, out var from);
            if (status != Status.Ok)
                return status;
            if (from!.Names != null)
                status = FlushNamed(from);
            else if (from.Path.Length == 0)
                status = FlushAll();                            // also when a volume is mounted there
            else if ((status = Locate(from, string.Empty, FileRights.None, out var place)) == Status.Ok && place.Volume != null)
                status = Within(place.Volume, () => place.Volume.Driver.Flush());
            _sessions.Leave(from);
            return status;
        }

        // The volumes that the names are on. One that is no volume's is on none.
        private Status FlushNamed(Session from)
        {
            MountedVolume? before = null;
            foreach (var named in from.Names!)
            {
                var status = Locate(from, named.Name, FileRights.None, out var place);
                var volume = place.Volume;
                if (status == Status.Ok && volume != null && volume != before)
                    status = Within(volume, () => volume.Driver.Flush());
                if (status != Status.Ok)
                    return status;
                before = volume;
            }

            return Status.Ok;
        }

        /// <summary>Every volume; the first failure, once all were tried.</summary>
        public Status FlushAll()
        {
            var first = Status.Ok;
            foreach (var volume in _mounts.All())
            {
                var status = Within(volume, () => volume.Driver.Flush());
                // One that has gone or lost its driver meanwhile has nothing left to flush.
                if (first == Status.Ok && status != Status.DeviceRemoved && status != Status.PeerDied)
                    first = status;
            }

            return first;
        }

        public Status Close()
        {
            var status = Enter(FileRights.None, out var session);
            if (status != Status.Ok)
                return status;
            _sessions.Close(session!);
            _sessions.Leave(session!);
            return Status.Ok;
        }

        public Status NextVolume(ulong after, out ulong number, out string path, out string format, out string label, out ulong totalBytes, out ulong freeBytes,
            out bool isReadOnly)
        {
            number = totalBytes = freeBytes = 0;
            path = format = label = string.Empty;
            isReadOnly = false;
            var status = Enter(FileRights.None, out var caller);
            if (status != Status.Ok)
                return status;
            var isAdmin = SessionTable.IsAdmin(caller!.Badge);
            _sessions.Leave(caller);
            if (!isAdmin)
                return Status.MissingRights;
            MountedVolume? found = null;
            foreach (var volume in _mounts.All())
            {
                if (volume.Number > after && (found == null || volume.Number < found.Number))
                    found = volume;
            }

            if (found == null)
                return Status.NotFound;
            // When it is busy, what it said last.
            Within(found, () => found.Describe());
            number = found.Number;
            path = FilePath.Join(found.Path);
            format = found.Format;
            label = found.Label;
            totalBytes = found.TotalBytes;
            freeBytes = found.FreeBytes;
            isReadOnly = found.IsReadOnly;
            return Status.Ok;
        }

        public Status MaxBytes(out uint bytes)
        {
            bytes = 0;
            var status = Enter(FileRights.None, out var session);
            if (status != Status.Ok)
                return status;
            if (session!.IsDirectory || session.Volume == null)
                status = Status.WrongType;
            else
                bytes = session.Volume.MaxBytes;
            _sessions.Leave(session);
            return status;
        }

        private Status Enter(FileRights rights, out Session? session)
        {
            var status = _sessions.Enter(IpcServer.CallerBadge, out session);
            if (status != Status.Ok || Allows(session!.Rights, rights))
                return status;
            _sessions.Leave(session);
            return Status.MissingRights;
        }

        private const FileRights AllRights = FileRights.Read | FileRights.Write | FileRights.List;

        private static bool Allows(FileRights has, FileRights needed) => (needed & ~((has & FileRights.Read) != 0 ? has | FileRights.List : has)) == 0;

        private static FileRights NeededFor(FileRights rights, FileCreation creation) => creation == FileCreation.Never ? rights : rights | FileRights.Write;

        private static NamedPath? Named(Session from, string name)
        {
            foreach (var each in from.Names ?? new NamedPath[0])
            {
                if (each.Name == name)
                    return each;
            }

            return null;
        }

        // Where `path` starts to be followed from `from`: from there itself, or from the top of a volume that is mounted below it. What is `needed` counts for
        // a session that has names, each of which has rights of its own; for others the caller has looked.
        private Status Locate(Session from, string path, FileRights needed, out Place place)
        {
            place = default;
            if (from.Names != null)
            {
                var named = Named(from, path);
                if (named == null)
                    return Status.InvalidArgument;
                if (!Allows(named.Rights, needed))
                    return Status.MissingRights;
                var status = _sessions.Enter(from.Root, out var root);
                return status == Status.Ok ? Locate(root!, named.Path, needed, out place) : status;
            }

            var names = FilePath.Split(path);
            if (names == null)
                return Status.InvalidArgument;
            if (names.Length == 0 && from.Volume != null)
            {
                place = new Place(from.Path, from.Volume, from.Node, names);
                return Status.Ok;
            }

            if (!from.IsDirectory)
                return Status.WrongType;
            var full = FilePath.Combine(from.Path, names);
            if (_mounts.IsVirtual(full))
            {
                place = new Place(full, null, 0, new string[0]);
                return Status.Ok;
            }

            // Nothing there also when it is in /Volumes and not mounted, whatever the volume at / has by that name.
            var volume = _mounts.Find(full);
            if (volume == null)
                return Status.NotFound;
            // What this session is on already may have gone, and another be mounted in its place.
            place = from.Volume != null && volume.Path.Length <= from.Path.Length ? new Place(full, from.Volume, from.Node, names)
                : new Place(full, volume, IFileSystemDriver.RootNode, FilePath.Skip(full, volume.Path.Length), isStart: names.Length == 0);
            return HidesTheSystems(from) ? KeepOut(place, SystemLayout.Hidden, Status.NotFound) : Status.Ok;
        }

        private static bool HidesTheSystems(Session from) => ServiceRoles.Has(from.Root, ServiceRoles.PickedFiles);

        // Within the volume: what the first `count` names lead to. The node is held, unless it is where the place starts (LetGo).
        private static Status Follow(Place place, int count, out ulong node)
        {
            node = place.Node;
            for (var i = 0; i < count; i++)
            {
                var status = place.Volume!.Driver.Lookup(node, place.Names[i], out var next);
                LetGo(place, node);
                if (status != Status.Ok)
                    return status;
                node = next;
            }

            return Status.Ok;
        }

        // Whether whoever has `from` may change what is at the place (ServiceRoles.FileEditor, #174), also with a session that was opened through
        // the badge with that role.
        private static Status MayChange(Session from, Place place) =>
            ServiceRoles.Has(from.Root, ServiceRoles.FileEditor) ? KeepOut(place, SystemLayout.Protected, Status.MissingRights) : Status.Ok;

        // `refusal` for what is one of these directories of the system volume, or in one.
        private static Status KeepOut(Place place, string[] directories, Status refusal)
        {
            if (place.Volume == null || place.Volume.Path.Length != 0 || place.Path.Length == 0)
                return Status.Ok;
            var top = place.Path[0];
            foreach (var name in directories)
            {
                // Also when there is none: nobody else makes it.
                if (FilePath.AreAlike(top, name))
                    return refusal;
            }

            return Within(place.Volume, () =>
            {
                // A volume can have a second name for a directory, as FAT's short ones.
                var driver = place.Volume.Driver;
                var status = driver.Lookup(IFileSystemDriver.RootNode, top, out var node);
                if (status != Status.Ok)
                    return status == Status.NotFound ? Status.Ok : status;
                for (var i = 0; status == Status.Ok && i < directories.Length; i++)
                {
                    status = driver.Lookup(IFileSystemDriver.RootNode, directories[i], out var other);
                    if (status == Status.Ok)
                    {
                        place.Volume.Release(other);
                        status = other == node ? refusal : Status.Ok;
                    }
                    else if (status == Status.NotFound)
                    {
                        status = Status.Ok;
                    }
                }

                place.Volume.Release(node);
                return status;
            });
        }

        private static void LetGo(Place place, ulong node)
        {
            if (node != place.Node)
                place.Volume!.Release(node);
        }

        private Status OpenFrom(Session from, string path, FileRights rights, FileCreation creation, out Endpoint session, out bool isDirectory)
        {
            session = default;
            isDirectory = false;
            var status = Locate(from, path, NeededFor(rights, creation), out var place);
            if (status != Status.Ok)
                return status;
            if (creation == FileCreation.Always && place.Names.Length == 0)
                return Status.AlreadyExists;
            if (place.Volume is { IsReadOnly: true } && (rights & FileRights.Write) != 0)
                return Status.MissingRights;
            if ((rights & FileRights.Write) != 0 || creation != FileCreation.Never)
                status = MayChange(from, place);
            if (status != Status.Ok)
                return status;
            // First, so that nothing is created for a session there is no room for.
            var opened = _sessions.Add(from, rights);
            if (opened == null)
                return Status.QuotaExceeded;
            if (place.Volume == null)
                opened.Set(place.Path, null, 0, true);
            else
                status = Within(place.Volume, () => OpenNode(place, creation, opened));
            isDirectory = opened.IsDirectory;
            // Or everything in it could be reached.
            if (status == Status.Ok && from.Names != null && isDirectory && rights != FileRights.List)
                status = Status.WrongType;
            if (status == Status.Ok)
                session = _mint(opened.Badge, out status);
            // The caller has its own copy once the reply has gone.
            if (status == Status.Ok)
                IpcServer.ReleaseAfterReply(session.Handle);
            if (status != Status.Ok)
                _sessions.Close(opened);
            _sessions.Leave(opened);
            return status;
        }

        private Status OpenNode(Place place, FileCreation creation, Session opened)
        {
            var driver = place.Volume!.Driver;
            ulong node = 0;
            Status status;
            if (place.Names.Length == 0)
            {
                status = driver.Lookup(place.Node, string.Empty, out node);         // a hold of its own
            }
            else
            {
                status = Follow(place, place.Names.Length - 1, out var parent);
                if (status != Status.Ok)
                    return status;
                var name = place.Names[place.Names.Length - 1];
                status = creation == FileCreation.Always ? Status.NotFound : driver.Lookup(parent, name, out node);
                if (status == Status.NotFound && creation != FileCreation.Never)
                {
                    status = driver.Create(parent, name, false, _time(), out node);
                    // Somebody else was faster.
                    if (status == Status.AlreadyExists && creation == FileCreation.IfMissing)
                        status = driver.Lookup(parent, name, out node);
                }

                LetGo(place, parent);
            }

            if (status != Status.Ok)
                return status;
            status = driver.GetAttributes(node, out var isDirectory, out _, out _, out _);
            opened.Set(place.Path, place.Volume, node, isDirectory);        // from here on the session's to release
            return status;
        }

        // `action` on the directory that `path` is in and the last name of it.
        private Status InParent(string path, Func<MountedVolume, ulong, string, Status> action, bool forCreation)
        {
            var status = Enter(FileRights.Write, out var from);
            if (status != Status.Ok)
                return status;
            status = Locate(from!, path, FileRights.Write, out var place);
            // The directory itself, a volume's top, or one that is no volume's.
            if (status == Status.Ok && (place.Names.Length == 0 || place.IsStart))
                status = forCreation ? Status.AlreadyExists : Status.MissingRights;
            if (status == Status.Ok)
                status = MayChange(from!, place);
            if (status == Status.Ok)
            {
                status = Within(place.Volume!, () =>
                {
                    var followed = Follow(place, place.Names.Length - 1, out var parent);
                    if (followed != Status.Ok)
                        return followed;
                    followed = action(place.Volume!, parent, place.Names[place.Names.Length - 1]);
                    LetGo(place, parent);
                    return followed;
                });
            }

            _sessions.Leave(from!);
            return status;
        }

        private static Status Rename(Place old, Place place)
        {
            if (old.Names.Length == 0 || old.IsStart)
                return Status.MissingRights;
            if (place.Names.Length == 0 || place.IsStart)
                return Status.AlreadyExists;
            return InParents(old, place, (driver, parent, newParent) =>
                driver.Rename(parent, old.Names[old.Names.Length - 1], newParent, place.Names[place.Names.Length - 1]));
        }

        private static Status Exchange(Place one, Place other)
        {
            if (one.Names.Length == 0 || one.IsStart || other.Names.Length == 0 || other.IsStart)
                return Status.MissingRights;
            // A directory has one number however it was reached.
            return InParents(one, other, (driver, parent, otherParent) =>
                parent == otherParent ? driver.Exchange(parent, one.Names[one.Names.Length - 1], other.Names[other.Names.Length - 1]) : Status.InvalidArgument);
        }

        private static Status InParents(Place old, Place place, Func<IFileSystemDriver, ulong, ulong, Status> action)
        {
            if (old.Volume != place.Volume)
                return Status.InvalidArgument;
            return Within(old.Volume!, () =>
            {
                var status = Follow(old, old.Names.Length - 1, out var parent);
                if (status != Status.Ok)
                    return status;
                status = Follow(place, place.Names.Length - 1, out var newParent);
                if (status == Status.Ok)
                {
                    status = action(old.Volume!.Driver, parent, newParent);
                    LetGo(place, newParent);
                }

                LetGo(old, parent);
                return status;
            });
        }

        // The volume's own entries, then what is mounted in the directory.
        private Status ReadDirectory(Place place, bool hidesTheSystems, ulong position, out ulong next, out string name, out bool isDirectory, out ulong length, out ulong modified)
        {
            next = length = modified = 0;
            name = string.Empty;
            isDirectory = false;
            if (place.Volume != null && (position & MountedBit) == 0)
            {
                var status = place.Volume.TryEnter();
                if (status != Status.Ok)
                    return status;
                for (next = position; status == Status.Ok;)
                {
                    position = next;
                    status = place.Volume.Driver.ReadDirectory(place.Node, position, out next, out name, out isDirectory, out length, out modified);
                    if (status == Status.Ok && (next <= position || next > IFileSystemDriver.LastPosition))
                        status = Status.DeviceError;                                // or this would never end
                    // A name that nobody could open, or that something mounted hides, is not given.
                    if (status == Status.Ok && FilePath.IsName(name) && !_mounts.Hides(place.Path, name) && !(hidesTheSystems && IsHidden(place, name)))
                        break;
                }

                place.Volume.Exit();
                if (status != Status.NotFound)
                    return status;
                position = 0;
            }

            length = modified = 0;
            isDirectory = true;
            if (!_mounts.NextIn(place.Path, position & ~MountedBit, out var number, out name))
                return Status.NotFound;
            next = MountedBit | number;
            return Status.Ok;
        }

        private static bool IsHidden(Place place, string name)
        {
            var isHidden = false;
            foreach (var each in SystemLayout.Hidden)
                isHidden |= place.Path.Length == 0 && FilePath.AreAlike(each, name);
            return isHidden;
        }

        private delegate Status Request(Session file, out MemoryObject returned);

        // A read or write, whose buffer goes back to the caller whatever happens.
        private Status Move(FileRights rights, uint count, MemoryObject buffer, out MemoryObject returned, Request request)
        {
            MemoryObject back = default;
            var status = OnFile(rights, file =>
            {
                if (count > file.Volume!.MaxBytes)
                    return Status.InvalidArgument;
                return request(file, out back);
            });
            returned = back.IsValid ? back : StillHere(buffer);
            if (returned.IsValid)
                IpcServer.ReleaseAfterReply(returned.Handle);
            return status;
        }

        // It never left when the driver could not pay for it or had died; only one that dies with it takes it along.
        private static MemoryObject StillHere(MemoryObject buffer)
        {
            var pages = PageBuffer.Open(buffer, out _);
            return pages == null ? default : pages.Detach();
        }

        private Status OnFile(FileRights rights, Func<Session, Status> action)
        {
            var status = Enter(rights, out var session);
            if (status != Status.Ok)
                return status;
            status = session!.IsDirectory || session.Volume == null ? Status.WrongType : Within(session.Volume, () => action(session));
            _sessions.Leave(session);
            return status;
        }

        private static Status Within(MountedVolume volume, Func<Status> action)
        {
            var status = volume.TryEnter();
            if (status != Status.Ok)
                return status;
            status = action();
            volume.Exit();
            // Its driver died, or its device went, under the call.
            return volume.End is var end && end != Status.Ok ? end : status;
        }

        /// <summary>A path on its way: the names that are left to follow from a node of a volume, or a directory that only leads to volumes.</summary>
        private readonly struct Place
        {
            public Place(string[] path, MountedVolume? volume, ulong node, string[] names, bool isStart = false)
            {
                IsStart = isStart;
                Path = path;
                Volume = volume;
                Node = node;
                Names = names;
            }

            /// <summary>All of it, from <c>/</c>.</summary>
            public string[] Path { get; }

            public MountedVolume? Volume { get; }

            public ulong Node { get; }

            public string[] Names { get; }

            /// <summary>It is the directory that the caller has, which nobody may remove or rename through itself, also where names lead to it (#74).</summary>
            public bool IsStart { get; }
        }
    }
}
