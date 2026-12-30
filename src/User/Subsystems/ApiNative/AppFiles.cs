#nullable enable
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Subsystems;
using DotOS.User.Runtime;

namespace DotOS.ApiNative
{
    /// <summary>One directory of an app that runs. All of it under the lock of <see cref="AppFiles"/>.</summary>
    internal sealed class OpenDirectory
    {
        /// <summary>Kept here once the app asked for the directory, except while <see cref="IsOpening"/>. What the app has is opened through it, and ends with it.</summary>
        public Endpoint Session { get; set; }

        /// <summary>The most that the app can do with what it has.</summary>
        public FileRights Given { get; set; }

        /// <summary>A call has taken <see cref="Session"/> and will put it back.</summary>
        public bool IsOpening { get; set; }
    }

    /// <summary>One run of an app, as far as files go.</summary>
    internal sealed class FilesRun
    {
        public FilesRun(ulong app, string name)
        {
            App = app;
            Name = name;
        }

        public ulong App { get; }

        public string Name { get; }

        public OpenDirectory Own { get; } = new OpenDirectory();

        public OpenDirectory Shared { get; } = new OpenDirectory();

        /// <summary>What a shell named for a command (#228), and the rest of what was typed; set before it runs.</summary>
        public Endpoint Handed { get; set; }

        public string HandedText { get; set; } = string.Empty;

        /// <summary>How often it ended, so that a session opened for one that has gone is not kept.</summary>
        public int Ends { get; set; }
    }

    /// <summary>
    /// The files that apps get (#74, #227): each its own directory, to read and, when its manifest says so and the owner has nothing against it, to write; and the one that
    /// apps share, as far as the owner said yes.
    /// </summary>
    internal sealed class AppFiles
    {
        private const FileRights All = FileRights.Read | FileRights.Write;

        private readonly AppGrants _grants;
        private Lock _lock = new Lock();
        private Endpoint _data;
        private Endpoint _shared;
        private bool _isCleaning;                   // what an earlier ApiNative had open is being closed
        private bool _isClean;

        public AppFiles(AppGrants grants) => _grants = grants;

        /// <summary>FileSystem as <c>/Data</c> and as <c>/Shared</c>, once. False when it was done already.</summary>
        public bool Use(Endpoint data, Endpoint shared)
        {
            _lock.Enter();
            var isFirst = !_data.IsValid;
            if (isFirst)
            {
                _data = data;
                _shared = shared;
            }

            _lock.Exit();
            return isFirst;
        }

        /// <summary>A session for the app to its own directory, as <see cref="INativeApi.Data"/>.</summary>
        public Status OpenOwn(FilesRun run, AppManifest manifest, out Endpoint session)
        {
            session = default;
            if (!_data.IsValid)
                return Status.NotFound;
            if (!FileNames.IsSafe(run.Name))
                return Status.InvalidArgument;
            var status = OwnRights(run, manifest, out var rights);
            return status == Status.Ok ? Open(run, run.Own, manifest, rights, out session) : status;
        }

        /// <summary>A session for the app to the directory that apps share, as <see cref="INativeApi.SharedData"/>.</summary>
        public Status OpenShared(FilesRun run, AppManifest manifest, FileRights wanted, out Endpoint session, out FileRights allowed)
        {
            session = default;
            allowed = FileRights.None;
            var asked = manifest.Permissions & Permissions(wanted);
            if (asked == AppPermissions.None || !_shared.IsValid)
                return Status.NotFound;
            if (!_grants.HasAsked(run.Name, run.App, asked))
                return Status.WouldBlock;
            _grants.TryAsked(run.Name, run.App, asked, out var granted);
            var rights = Rights(granted);
            if (rights == FileRights.None)
                return Status.MissingRights;
            var status = Open(run, run.Shared, manifest, rights, out session);
            if (status == Status.Ok)
                allowed = rights;
            return status;
        }

        /// <summary>
        /// Closes what an app has open with more rights than the owner lets it have by now, if that is known. What it may still have it gets when it asks again. True when something
        /// was closed.
        /// </summary>
        public bool Check(FilesRun run, AppManifest manifest)
        {
            var isOwn = Exceeds(run.Own, () => !_grants.TryAllowed(run.Name, manifest, out var allowed) || (allowed & AppPermissions.DataWrite) != 0 ? All : FileRights.Read);
            var isShared = Exceeds(run.Shared, () => _grants.TryAsked(run.Name, run.App, manifest.Permissions & AppPermissions.Shared, out var granted) ? Rights(granted) : All);
            return isOwn | isShared;
        }

        /// <summary>The app ended; it may start again. What it had open is the caller's to <see cref="Close"/>, which can take as long as a disk does.</summary>
        public Endpoint[] End(FilesRun run)
        {
            _lock.Enter();
            run.Ends++;
            var own = Take(run.Own);
            var shared = Take(run.Shared);
            _lock.Exit();
            return own.IsValid && shared.IsValid ? new[] { own, shared } : own.IsValid ? new[] { own } : shared.IsValid ? new[] { shared } : new Endpoint[0];
        }

        /// <summary>With each goes everything that was opened through it, whoever has it by now.</summary>
        public static void Close(params Endpoint[] sessions)
        {
            foreach (var session in sessions)
            {
                if (!session.IsValid)
                    continue;
                new FileSystemProxy(session).Close();
                session.Close();
            }
        }

        // To change its files only when the manifest says so and the owner has nothing against it.
        private Status OwnRights(FilesRun run, AppManifest manifest, out FileRights rights)
        {
            rights = FileRights.Read;
            if ((manifest.Permissions & AppPermissions.DataWrite) == 0)
                return Status.Ok;
            var status = _grants.Read(run.Name, manifest, out var allowed);
            if ((allowed & AppPermissions.DataWrite) != 0)
                rights = All;
            // It is being started again. Reading alone would look to the app like a no.
            return status == Status.PeerDied ? Status.WouldBlock : Status.Ok;
        }

        private static AppPermissions Permissions(FileRights rights) =>
            ((rights & FileRights.Read) != 0 ? AppPermissions.SharedRead : AppPermissions.None) | ((rights & FileRights.Write) != 0 ? AppPermissions.SharedWrite : AppPermissions.None);

        private static FileRights Rights(AppPermissions permissions) =>
            ((permissions & AppPermissions.SharedRead) != 0 ? FileRights.Read : FileRights.None) | ((permissions & AppPermissions.SharedWrite) != 0 ? FileRights.Write : FileRights.None);

        private Status Open(FilesRun run, OpenDirectory directory, AppManifest manifest, FileRights rights, out Endpoint session)
        {
            session = default;
            _lock.Enter();
            // One call for each app and directory at a time, so that a slow disk keeps no more threads than there are apps.
            var isBusy = directory.IsOpening || _isCleaning;
            var isFirst = !isBusy && !_isClean;
            _isCleaning |= isFirst;
            var ends = run.Ends;
            // This call's alone until it is over, so that the app's end does not close it meanwhile.
            var held = isBusy ? default : directory.Session;
            if (!isBusy)
            {
                directory.IsOpening = true;
                directory.Session = default;
                directory.Given = held.IsValid ? directory.Given | rights : rights;
            }

            _lock.Exit();
            if (isBusy)
                return Status.WouldBlock;
            if (isFirst)
            {
                // Not when Init gives the capabilities: that is before it starts FileSystem.
                new FileSystemProxy(_data).Close();
                new FileSystemProxy(_shared).Close();
                _lock.Enter();
                _isClean = true;
                _isCleaning = false;
                _lock.Exit();
            }

            var status = OpenThrough(directory == run.Own ? _data : _shared, directory == run.Own ? run.Name : string.Empty, rights, ref held, out session);
            _lock.Enter();
            // The app may have ended meanwhile, and nobody closed this for it.
            var isOver = run.Ends != ends;
            directory.IsOpening = false;
            if (!isOver)
                directory.Session = held;
            _lock.Exit();
            if (isOver)
            {
                Close(held);
                status = status == Status.Ok ? Status.PeerDied : status;
            }
            else if (Check(run, manifest) && status == Status.Ok)
            {
                // What the owner took away while this was made did not find it.
                status = Status.WouldBlock;
            }

            if (status == Status.Ok)
                return status;
            if (session.IsValid)
                session.Close();
            session = default;
            return status;
        }

        // The kept one is made anew when it was lost with its driver or FileSystem.
        private static Status OpenThrough(Endpoint root, string name, FileRights rights, ref Endpoint held, out Endpoint session)
        {
            session = default;
            if (held.IsValid)
            {
                var again = new FileSystemProxy(held).Open(string.Empty, rights, FileCreation.Never, out session, out _);
                if (again != Status.PeerDied && again != Status.DeviceRemoved)
                    return again;
                Close(held);
                held = default;
            }

            var files = new FileSystemProxy(root);
            var status = files.Open(name, All, FileCreation.Never, out var opened, out var isDirectory);
            if (status == Status.NotFound && name.Length != 0)
            {
                status = files.MakeDirectory(name);
                if (status == Status.Ok || status == Status.AlreadyExists)
                    status = files.Open(name, All, FileCreation.Never, out opened, out isDirectory);
            }

            if (status == Status.Ok && !isDirectory)
                status = Status.WrongType;
            if (status == Status.Ok)
                status = new FileSystemProxy(opened).Open(string.Empty, rights, FileCreation.Never, out session, out _);
            if (status == Status.Ok)
                held = opened;
            else
                Close(opened);
            return status;
        }

        private bool Exceeds(OpenDirectory directory, System.Func<FileRights> allowed)
        {
            _lock.Enter();
            var isOpen = directory.Session.IsValid && !directory.IsOpening;     // a call that opens it looks itself, afterwards
            _lock.Exit();
            if (!isOpen)
                return false;
            var rights = allowed();
            _lock.Enter();
            var taken = !directory.IsOpening && (directory.Given & ~rights) != 0 ? Take(directory) : default;
            _lock.Exit();
            Close(taken);
            return taken.IsValid;
        }

        private static Endpoint Take(OpenDirectory directory)
        {
            var session = directory.Session;
            directory.Session = default;
            directory.Given = FileRights.None;
            return session;
        }
    }
}
