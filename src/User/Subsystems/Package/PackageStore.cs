#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Crypto;
using DotKernel.Interfaces;
using DotKernel.Subsystems;
using DotKernel.User.Runtime;

namespace DotKernel.PackageSubsystem
{
    /// <summary>
    /// The installed apps in <c>/Apps</c> (#78, docs/toolchain.md, "Packages"). Each has a directory of its name with a numbered directory for each
    /// version and <see cref="TwoCopies"/> that say which one is current. A version is there as a whole and flushed before they name it, and
    /// is removed only after they no longer do, so whenever the power goes the current version is a whole one. What an interrupted change
    /// left is cleared away when the store is opened. For one thread at a time. Pure: tested on the host.
    /// </summary>
    internal sealed class PackageStore
    {
        /// <summary>What ApiNative, which passes programs on, has room for.</summary>
        public const ulong MaxProgramBytes = 16 * 1024 * 1024;

        private const string AppKind = "App";
        private const string HeaderName = "package";
        private const string FilesName = "files";
        private const int BufferBytes = 64 * 1024;
        private const int NumberDigits = 6;
        private const int LastNumber = 999_999;

        private readonly OpenedDirectory _apps;
        private readonly OpenedDirectory _data;
        private readonly P384PublicKey _key;
        private readonly string _architecture;
        private readonly List<InstalledApp> _installed = new List<InstalledApp>();
        private bool _isOpen;

        /// <param name="apps">The capability to <c>/Apps</c>.</param>
        /// <param name="data">The one to <c>/Data</c>, where an app's own directory has its name.</param>
        public PackageStore(OpenedDirectory apps, OpenedDirectory data, P384PublicKey key, string architecture)
        {
            _apps = apps;
            _data = data;
            _key = key;
            _architecture = architecture;
        }

        public Status At(uint index, out InstalledApp? app)
        {
            app = null;
            var status = Open();
            if (status != Status.Ok)
                return status;
            if (index >= (uint)_installed.Count)
                return Status.NotFound;
            app = _installed[(int)index];
            return Status.Ok;
        }

        /// <param name="anyVersion">Also the one that is there, or an older one: for a developer.</param>
        public Status Install(OpenedFile package, bool anyVersion, out PackageHeader? header, out string problem)
        {
            header = null;
            problem = "the system volume cannot be used";
            var status = Open();
            ulong contents = 0;
            if (status == Status.Ok)
                status = ReadPackage(package, out header, out contents, out problem);
            if (status != Status.Ok || header == null)
                return status;
            if (header.Kind != AppKind)
                return Refuse(Status.NotImplemented, "only apps can be installed, and this is '" + header.Kind + "'", out problem);
            var program = header.Find(_architecture, PackageHeader.ProgramPath);
            if (program == null || program.Architecture != _architecture)
                return Refuse(Status.NotImplemented, "it has no program for " + _architecture, out problem);
            if (program.Length > MaxProgramBytes)
                return Refuse(Status.NotImplemented, "its program is too large", out problem);
            var app = Find(header.Name);
            var installed = app?.Current;
            if (!anyVersion && installed != null && header.Version.CompareTo(installed.Header.Version) <= 0)
                return Refuse(Status.AlreadyExists, installed.Header.Version.ToString() + " is installed", out problem);

            return Add(package, header, contents, app, out problem);
        }

        public Status Rollback(string name, out PackageVersion version)
        {
            version = default;
            var status = Open();
            var app = Find(name);
            if (status != Status.Ok || app?.Previous == null)
                return status == Status.Ok ? Status.NotFound : status;
            status = Choose(app, app.Previous, app.Current);
            if (status == Status.Ok)
                version = app.Current!.Header.Version;
            return status;
        }

        /// <summary>The app is gone once this has said so on disk; what cannot be removed at once goes when the store is opened next.</summary>
        public Status Uninstall(string name, bool withData)
        {
            var status = Open();
            var app = Find(name);
            if (status != Status.Ok || app == null)
                return status == Status.Ok ? Status.NotFound : status;
            status = Choose(app, null, null);
            if (status != Status.Ok)
                return status;
            _installed.Remove(app);
            status = RemoveApp(name);
            if (withData)
            {
                var removed = Remove(_data, name);
                status = status == Status.Ok ? removed : status;
            }

            var flushed = _apps.Flush();
            return status == Status.Ok ? flushed : status;
        }

        /// <summary>The current version's program, for <paramref name="take"/> to read; its length is what the header says.</summary>
        public Status Program(string name, Func<OpenedFile, int, Status> take)
        {
            var status = Open();
            var app = Find(name);
            if (status != Status.Ok || app?.Current == null)
                return status == Status.Ok ? Status.NotFound : status;
            var listed = app.Current.Header.Find(_architecture, PackageHeader.ProgramPath);
            if (listed == null || listed.Length > MaxProgramBytes)
                return Status.NotFound;
            status = _apps.OpenFile(PathOf(name, app.Current.Number) + "/" + FilesName + "/" + PackageHeader.ProgramPath, FileRights.Read, FileCreation.Never, out var file);
            if (status != Status.Ok)
                return status;
            status = file.Length(out var length);
            if (status == Status.Ok)
                status = length == listed.Length ? take(file, (int)length) : Status.InvalidArgument;
            file.Close();
            return status;
        }

        private static Status Refuse(Status status, string why, out string problem)
        {
            problem = why;
            return status;
        }

        private InstalledApp? Find(string name)
        {
            foreach (var app in _installed)
            {
                if (app.Name == name)
                    return app;
            }

            return null;
        }

        // The header, once the key's signature over it holds and the file is as long as it says.
        private Status ReadPackage(OpenedFile package, out PackageHeader? header, out ulong contents, out string problem)
        {
            header = null;
            contents = 0;
            problem = "the package cannot be read";
            var prefix = new byte[PackageHeader.PrefixBytes];
            var status = package.Length(out var length);
            package.Seek(0);
            var read = 0;
            if (status == Status.Ok)
                status = package.Read(prefix, out read);
            if (status != Status.Ok)
                return status;
            if (read != prefix.Length || !PackageHeader.TryReadPrefix(prefix, out var textBytes))
                return Refuse(Status.InvalidArgument, "it is not a package", out problem);
            var text = new byte[textBytes];
            status = package.Read(text, out read);
            if (status != Status.Ok)
                return status;
            if (read != textBytes)
                return Refuse(Status.InvalidArgument, "it ends too early", out problem);
            header = PackageHeader.Read(text, _key, out problem);
            if (header == null)
                return Status.MissingRights;
            contents = (ulong)(PackageHeader.PrefixBytes + textBytes);
            if (length == contents + header.ContentBytes)
                return Status.Ok;
            header = null;
            return Refuse(Status.InvalidArgument, "it is not as long as it says", out problem);
        }

        private Status Add(OpenedFile package, PackageHeader header, ulong contents, InstalledApp? app, out string problem)
        {
            problem = "the system volume could not take it";
            var status = _apps.MakeDirectory(header.Name);
            if (status == Status.AlreadyExists)
                status = Status.Ok;
            var isNew = app == null;
            if (app == null)
            {
                app = new InstalledApp(header.Name);
                if (status == Status.Ok)
                    status = InApp(app.Name, own => app.Choice.Load(own, out _, out _));
            }

            var number = 0;
            if (status == Status.Ok)
                status = NextNumber(app.Name, out number);
            if (status != Status.Ok)
                return status;
            var path = PathOf(app.Name, number);
            status = Unpack(package, header, contents, path, ref problem);
            if (status == Status.Ok)
                status = _apps.Flush();
            var before = app.Previous;
            if (status == Status.Ok)
                status = Choose(app, new InstalledVersion(number, header), app.Current);
            if (status != Status.Ok)
            {
                // Whether the choice reached the disk is not known. This finds out, and clears away what is there of the version.
                _isOpen = false;
                Open();
                return status;
            }

            if (isNew)
                _installed.Add(app);
            // The one before the previous: it stays until the next start when it cannot be removed now.
            if (before != null)
                Remove(_apps, PathOf(app.Name, before.Number));
            problem = string.Empty;
            return Status.Ok;
        }

        private Status Unpack(OpenedFile package, PackageHeader header, ulong contents, string path, ref string problem)
        {
            var status = _apps.MakeDirectory(path);
            if (status == Status.Ok)
                status = _apps.MakeDirectory(path + "/" + FilesName);
            if (status != Status.Ok)
                return status;
            var buffer = new byte[BufferBytes];
            foreach (var file in header.Files)
            {
                if (file.Architecture != _architecture && file.Architecture != PackageHeader.AnyArchitecture)
                    continue;
                status = MakeDirectoriesOf(path + "/" + FilesName, file.Path);
                if (status != Status.Ok)
                    return status;
                status = Copy(package, contents + file.Offset, file, path + "/" + FilesName + "/" + file.Path, buffer, out var hash);
                if (status != Status.Ok)
                    return status;
                if (hash != file.Hash)
                    return Refuse(Status.InvalidArgument, file.Path + " is not the file that was signed", out problem);
            }

            // It says that the rest is there.
            status = _apps.OpenFile(path + "/" + HeaderName, FileRights.Write, FileCreation.Always, out var written);
            if (status != Status.Ok)
                return status;
            status = written.Write(header.Text);
            written.Close();
            return status;
        }

        private Status MakeDirectoriesOf(string under, string path)
        {
            for (var i = 0; i < path.Length; i++)
            {
                if (path[i] != '/')
                    continue;
                var status = _apps.MakeDirectory(under + "/" + path.Substring(0, i));
                if (status != Status.Ok && status != Status.AlreadyExists)
                    return status;
            }

            return Status.Ok;
        }

        // Hashed as it is copied: the package may be on a disk that somebody else writes to.
        private Status Copy(OpenedFile package, ulong at, PackageFile file, string to, byte[] buffer, out string hash)
        {
            hash = string.Empty;
            var status = _apps.OpenFile(to, FileRights.Write, FileCreation.Always, out var target);
            if (status != Status.Ok)
                return status;
            var hasher = Sha512Hasher.ForSha384();
            package.Seek(at);
            var left = file.Length;
            while (status == Status.Ok && left > 0)
            {
                var part = new Span<byte>(buffer).Slice(0, left < BufferBytes ? (int)left : BufferBytes);
                status = package.Read(part, out var read);
                if (status == Status.Ok && read != part.Length)
                    status = Status.InvalidArgument;
                if (status == Status.Ok)
                    status = target.Write(part);
                hasher.Append(part);
                left -= (ulong)part.Length;
            }

            target.Close();
            hash = Encodings.ToHex(hasher.Finish());
            return status;
        }

        // In one step on disk, then here.
        private Status Choose(InstalledApp app, InstalledVersion? current, InstalledVersion? previous)
        {
            var status = InApp(app.Name, own => app.Choice.Save(own, InstalledApp.Write(current, previous)));
            if (status != Status.Ok)
            {
                _isOpen = false;
                return status;
            }

            app.Current = current;
            app.Previous = previous;
            return Status.Ok;
        }

        // Within a session of the app's directory, which TwoCopies needs.
        private Status InApp(string name, Func<OpenedDirectory, Status> work)
        {
            var status = _apps.OpenDirectory(name, FileRights.Read | FileRights.Write, out var own);
            if (status != Status.Ok)
                return status;
            status = work(own);
            own.Close();
            return status;
        }

        // What is there, once; everything that no choice names goes.
        private Status Open()
        {
            if (_isOpen)
                return Status.Ok;
            _installed.Clear();
            _apps.Remove(PackageInbox.FileName);
            var status = Names(_apps, string.Empty, out var names);
            foreach (var name in names)
            {
                if (status != Status.Ok)
                    return status;
                if (!FileNames.IsSafe(name))
                    continue;
                status = OpenApp(name);
            }

            _isOpen = status == Status.Ok;
            return status;
        }

        private Status OpenApp(string name)
        {
            var app = new InstalledApp(name);
            byte[]? choice = null;
            var isDamaged = false;
            var status = InApp(name, own => app.Choice.Load(own, out choice, out isDamaged));
            // A file by that name is nobody's app.
            if (status == Status.WrongType)
                return Status.Ok;
            if (status != Status.Ok)
                return status;
            var current = 0;
            var previous = 0;
            if (isDamaged || (choice != null && !InstalledApp.TryRead(choice, out current, out previous)))
                Debug.Print("nobody can say which version of " + name + " was current: it has to be installed again");
            status = OpenVersion(name, current, out var version);
            if (status != Status.Ok)
                return status;
            app.Current = version;
            status = OpenVersion(name, previous, out version);
            if (status != Status.Ok)
                return status;
            app.Previous = version;
            if (app.Current == null && app.Previous != null)
            {
                app.Current = app.Previous;
                app.Previous = null;
                Debug.Print(name + " is " + app.Current.Header.Version.ToString() + " again: the version after it is damaged");
            }

            if (app.Current != null)
                _installed.Add(app);
            // The disk must not name a number that is free again: a version that is not whole yet could get it. When that cannot be
            // written, the numbers stay taken.
            var isOther = app.Current != null && (app.Current.Number != current || (app.Previous?.Number ?? 0) != previous);
            if (!isOther || InApp(name, own => app.Choice.Save(own, InstalledApp.Write(app.Current, app.Previous))) == Status.Ok)
                Clear(app);
            return Status.Ok;
        }

        // Null when its header is not there or not signed for this app. Its program is checked whenever it starts.
        private Status OpenVersion(string name, int number, out InstalledVersion? version)
        {
            version = null;
            if (number == 0)
                return Status.Ok;
            var status = _apps.OpenFile(PathOf(name, number) + "/" + HeaderName, FileRights.Read, FileCreation.Never, out var file);
            if (status == Status.NotFound)
                return Status.Ok;
            if (status != Status.Ok)
                return status;
            status = file.Length(out var length);
            var text = new byte[status == Status.Ok && length <= PackageHeader.MaxTextBytes ? (int)length : 0];
            var read = 0;
            if (status == Status.Ok)
                status = file.Read(text, out read);
            file.Close();
            if (status != Status.Ok)
                return status;
            var header = read == text.Length ? PackageHeader.Read(text, _key, out _) : null;
            if (header != null && header.Name == name && header.Kind == AppKind)
                version = new InstalledVersion(number, header);
            else
                Debug.Print("version " + number.ToString() + " of " + name + " is damaged");
            return Status.Ok;
        }

        // What an interrupted change left. Whatever cannot be removed is in nobody's way.
        private void Clear(InstalledApp app)
        {
            if (app.Current == null)
            {
                RemoveApp(app.Name);
                return;
            }

            if (Names(_apps, app.Name, out var names) != Status.Ok)
                return;
            foreach (var name in names)
            {
                var number = NumberOf(name);
                if (number != 0 && number != app.Current.Number && number != app.Previous?.Number)
                    Remove(_apps, app.Name + "/" + name);
            }
        }

        // The versions first, for good: with one of the choice's two files gone, the other can name them again.
        private Status RemoveApp(string name)
        {
            var status = Names(_apps, name, out var names);
            foreach (var version in names)
            {
                if (status == Status.Ok && NumberOf(version) != 0)
                    status = Remove(_apps, name + "/" + version);
            }

            if (status == Status.Ok)
                status = _apps.Flush();
            return status is Status.Ok or Status.NotFound ? Remove(_apps, name) : status;
        }

        private Status NextNumber(string app, out int number)
        {
            number = 0;
            var status = Names(_apps, app, out var names);
            foreach (var name in names)
                number = NumberOf(name) > number ? NumberOf(name) : number;
            number++;
            return status == Status.Ok && number > LastNumber ? Status.QuotaExceeded : status;
        }

        private static Status Names(OpenedDirectory from, string path, out List<string> names)
        {
            names = new List<string>();
            var status = from.OpenDirectory(path, FileRights.Read, out var directory);
            if (status != Status.Ok)
                return status;
            ulong position = 0;
            while ((status = directory.Next(ref position, out var entry)) == Status.Ok)
                names.Add(entry.Name);
            directory.Close();
            return status == Status.NotFound ? Status.Ok : status;
        }

        // With all that is in it; one that is not there is removed already.
        private static Status Remove(OpenedDirectory from, string path)
        {
            var status = Names(from, path, out var names);
            if (status == Status.NotFound)
                return Status.Ok;
            foreach (var name in names)
            {
                var removed = path.Length + 1 + name.Length > IFileSystem.MaxPathLength ? Status.InvalidArgument : Remove(from, path + "/" + name);
                if (removed != Status.Ok)
                    return removed;
            }

            return status is Status.Ok or Status.WrongType ? from.Remove(path) : status;
        }

        private static string PathOf(string app, int number)
        {
            var digits = number.ToString();
            while (digits.Length < NumberDigits)
                digits = "0" + digits;
            return app + "/" + digits;
        }

        // 0 for a name that is no version's.
        private static int NumberOf(string name)
        {
            if (name.Length != NumberDigits)
                return 0;
            var number = 0;
            for (var i = 0; i < name.Length; i++)
            {
                if (name[i] < '0' || name[i] > '9')
                    return 0;
                number = number * 10 + (name[i] - '0');
            }

            return number;
        }
    }
}
