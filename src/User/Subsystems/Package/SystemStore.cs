#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Crypto;
using DotOS.Interfaces;
using DotOS.Subsystems;

namespace DotOS.PackageSubsystem
{
    /// <summary>
    /// The two systems on the boot partition (#166, wiki page Package-service). <c>/EFI/BOOT</c> has the loaders of the one that starts and the <c>limine.conf</c> that
    /// belongs to them, <c>/EFI/PREVIOUS</c> those of the other. That file names the kernel and the initrd in <c>/EFI/dotOS/&lt;version&gt;</c>, wherever it is itself. A new system is written
    /// into the second place and flushed, and then the two change places in one write, so the firmware always finds a whole one. For one thread at a time. Pure: tested on the host.
    /// </summary>
    internal sealed class SystemStore
    {
        public const string Kind = "System";

        private const string Current = "BOOT";                      // the firmware's name for it
        private const string Previous = "PREVIOUS";
        private const string Systems = "dotOS";
        private const string ConfigName = "limine.conf";
        private const string NewConfigName = "limine.new";
        private const string HeaderName = "package";
        private const string SystemPath = "boot():/EFI/" + Systems + "/";

        // In a package.
        private const string LoaderPath = "loader.efi";
        private const string KernelPath = "kernel.elf";
        private const string InitrdPath = "initrd.tar";
        private const string NoticesPath = "notices/";

        private const int BufferBytes = 64 * 1024;
        private const ulong MaxConfigBytes = 64 * 1024;

        private static readonly Platform[] s_platforms =
        {
            new Platform("x64", "BOOTX64.EFI", "x86-64"), new Platform("arm64", "BOOTAA64.EFI", "aarch64"), new Platform("riscv64", "BOOTRISCV64.EFI", "riscv64"),
        };

        private readonly OpenedDirectory? _boot;
        private readonly P384PublicKey _key;

        /// <param name="boot">The capability to <c>/EFI</c>; null on a machine that does not start from there.</param>
        public SystemStore(OpenedDirectory? boot, P384PublicKey key)
        {
            _boot = boot;
            _key = key;
        }

        /// <summary>The versions of the system that starts next and of the other one; empty for the one that the disk was first written with.</summary>
        public Status Look(out string version, out bool hasPrevious, out string previous)
        {
            version = previous = string.Empty;
            hasPrevious = false;
            if (_boot == null)
                return Status.NotImplemented;
            var status = Read(Current, out var current);
            if (status != Status.Ok)
                return status;
            version = VersionOf(current);
            status = Read(Previous, out var other);
            if (status != Status.Ok)
                return status == Status.NotFound ? Status.Ok : status;
            hasPrevious = true;
            previous = VersionOf(other);
            return Status.Ok;
        }

        /// <summary>The two change places. <see cref="Status.NotFound"/> when there is no other.</summary>
        public Status Rollback(out string version)
        {
            version = string.Empty;
            if (_boot == null)
                return Status.NotImplemented;
            var status = Read(Previous, out var other);
            var platforms = new List<Platform>();
            if (status == Status.Ok)
                status = Platforms(Current, out platforms, out _);
            if (status == Status.Ok)
                status = HasLoaders(Previous, platforms);
            if (status == Status.Ok)
                status = _boot.Exchange(Current, Previous);
            if (status == Status.Ok)
                status = _boot.Flush();
            if (status == Status.Ok)
                version = VersionOf(other);
            return status;
        }

        /// <summary>
        /// Puts the system in <paramref name="package"/>, whose files begin at <paramref name="contents"/>, in the first place. Until all of it is known to be what was signed nothing
        /// changes; from then on the system before the current one is gone, and the current one stays whatever happens.
        /// </summary>
        public Status Install(OpenedFile package, PackageHeader header, ulong contents, out string problem)
        {
            if (_boot == null)
                return Refuse(Status.NotImplemented, "this machine does not start from the system volume", out problem);
            problem = "the boot partition cannot be read";
            var version = header.Version.ToString();
            var status = Read(Current, out var current);
            List<Platform>? platforms = null;
            if (status == Status.Ok)
                status = Platforms(Current, out platforms, out problem);
            if (status != Status.Ok)
                return status;
            if (current!.Header is { } installed && header.Version.CompareTo(installed.Version) <= 0)
                return Refuse(Status.AlreadyExists, installed.Version.ToString() + " is installed", out problem);
            if (SameName(current.Directory, version))
                return Refuse(Status.AlreadyExists, "the files of the current system are in the directory " + version, out problem);

            status = Choose(header, platforms!, out var files, out var config, out problem);
            var buffer = new byte[BufferBytes];
            var text = Array.Empty<byte>();
            if (status == Status.Ok)
                status = Check(package, contents, files, config!, buffer, out text, out problem);
            if (status != Status.Ok)
                return status;
            if (!TryFindDirectory(text, out var directory) || directory != version)
                return Refuse(Status.InvalidArgument, "its " + ConfigName + " does not name the files of " + version, out problem);

            problem = "the boot partition could not take it, and has only the current system now";
            status = Clear(current.Directory);
            if (status == Status.Ok)
                status = Write(package, header, contents, files, platforms!, text, buffer, ref problem);
            if (status != Status.Ok)
            {
                Clear(current.Directory);
                return status == Status.NoSpace ? Refuse(status, "there is no room for it, and there is only the current system now", out problem) : status;
            }

            problem = "the boot partition could not make it the current system";
            status = _boot.Exchange(Current, Previous);
            if (status == Status.NotImplemented)
                Clear(current.Directory);
            if (status == Status.Ok)
                status = _boot.Flush();
            if (status == Status.Ok)
                problem = string.Empty;
            return status;
        }

        // Which files of the package go where, from /EFI; but for limine.conf, which is the last.
        private static Status Choose(PackageHeader header, List<Platform> platforms, out List<Target> files, out PackageFile? config, out string problem)
        {
            files = new List<Target>();
            problem = string.Empty;
            config = header.Find(PackageHeader.AnyArchitecture, ConfigName);
            if (config == null || config.Length == 0 || config.Length > MaxConfigBytes)
                return Refuse(Status.InvalidArgument, "it has no " + ConfigName, out problem);
            var system = DirectoryOf(header.Version.ToString()) + "/";
            foreach (var platform in platforms)
            {
                var loader = header.Find(platform.Architecture, LoaderPath);
                var kernel = header.Find(platform.Architecture, KernelPath);
                var initrd = header.Find(platform.Architecture, InitrdPath);
                if (loader == null || kernel == null || initrd == null)
                    return Refuse(Status.NotImplemented, "it has no system for " + platform.Architecture + ", which this disk starts", out problem);
                files.Add(new Target(kernel, system + platform.DirectoryName + "/" + KernelPath));
                files.Add(new Target(initrd, system + platform.DirectoryName + "/" + InitrdPath));
                files.Add(new Target(loader, Previous + "/" + platform.LoaderName));
            }

            foreach (var file in header.Files)
            {
                if (file.Path.StartsWith(NoticesPath) && file.Path.IndexOf('/', NoticesPath.Length) < 0)
                    files.Add(new Target(file, Previous + "/" + file.Path.Substring(NoticesPath.Length)));
            }

            return Status.Ok;
        }

        // Reads all of it once, so that a damaged package costs nobody the previous system.
        private static Status Check(OpenedFile package, ulong contents, List<Target> files, PackageFile config, byte[] buffer, out byte[] text, out string problem)
        {
            var read = new byte[(int)config.Length];
            text = read;
            var status = CopyChecked(package, contents, config, buffer, (at, part) =>
            {
                part.AsSpan().CopyTo(read.AsSpan(at));
                return Status.Ok;
            }, out problem);
            foreach (var target in files)
            {
                if (status == Status.Ok)
                    status = CopyChecked(package, contents, target.File, buffer, (_, _) => Status.Ok, out problem);
            }

            return status;
        }

        private static Status CopyChecked(OpenedFile package, ulong contents, PackageFile file, byte[] buffer, PartTaker take, out string problem)
        {
            problem = "the package cannot be read";
            var status = PackageReader.Copy(package, contents + file.Offset, file, buffer, take, out var hash);
            return status == Status.Ok && hash != file.Hash ? Refuse(Status.InvalidArgument, file.Path + " is not the file that was signed", out problem) : status;
        }

        // limine.conf has its name once everything else is on the disk, so where it is, a whole system is.
        private Status Write(OpenedFile package, PackageHeader header, ulong contents, List<Target> files, List<Platform> platforms, byte[] config, byte[] buffer, ref string problem)
        {
            var system = DirectoryOf(header.Version.ToString());
            var status = Make(Systems);
            if (status == Status.Ok)
                status = Make(system);
            foreach (var platform in platforms)
            {
                if (status == Status.Ok)
                    status = Make(system + "/" + platform.DirectoryName);
            }

            foreach (var target in files)
            {
                if (status == Status.Ok)
                    status = Fill(target, package, contents, buffer, ref problem);
            }

            if (status == Status.Ok)
                status = WriteFile(Previous + "/" + HeaderName, header.Text);
            if (status == Status.Ok)
                status = WriteFile(Previous + "/" + NewConfigName, config);
            if (status == Status.Ok)
                status = _boot!.Flush();
            if (status == Status.Ok)
                status = _boot!.Rename(Previous + "/" + NewConfigName, Previous + "/" + ConfigName);
            return status == Status.Ok ? _boot!.Flush() : status;
        }

        private Status Fill(Target target, OpenedFile package, ulong contents, byte[] buffer, ref string problem)
        {
            var taken = _boot!.OpenFile(target.Path, FileRights.Write, FileCreation.Always, out var file);
            if (taken != Status.Ok)
                return taken;
            var status = CopyChecked(package, contents, target.File, buffer, (_, part) => taken = file.Write(part), out var why);
            file.Close();
            // What the disk says has its own words.
            if (status != Status.Ok && taken == Status.Ok)
                problem = why;
            return status;
        }

        private Status WriteFile(string path, byte[] bytes)
        {
            var status = _boot!.OpenFile(path, FileRights.Write, FileCreation.Always, out var file);
            if (status != Status.Ok)
                return status;
            status = file.Write(bytes);
            file.Close();
            return status;
        }

        // Makes the second place, or empties it: first what says that a system is there. Every other system's files go with it.
        private Status Clear(string currentDirectory)
        {
            var status = Make(Previous);
            if (status == Status.Ok)
                status = _boot!.Remove(Previous + "/" + ConfigName);
            if (status is Status.Ok or Status.NotFound)
                status = _boot!.Flush();
            if (status == Status.Ok)
                status = ClearDirectory(Previous, string.Empty, directoriesOnly: false);
            return status == Status.Ok ? ClearDirectory(Systems, currentDirectory, directoriesOnly: true) : status;
        }

        private Status ClearDirectory(string path, string kept, bool directoriesOnly)
        {
            var status = NumberedNames.In(_boot!, path, out var names);
            if (status == Status.NotFound)
                return Status.Ok;
            foreach (var name in names)
            {
                if (status != Status.Ok)
                    return status;
                if (SameName(name, kept))
                    continue;
                var full = path + "/" + name;
                var isDirectory = false;
                if (directoriesOnly)
                {
                    status = _boot!.Stat(full, out var entry);
                    isDirectory = entry?.IsDirectory ?? false;
                }

                if (status == Status.Ok && (isDirectory || !directoriesOnly))
                    status = FileTree.Remove(_boot!, full);
            }

            return status;
        }

        private Status Make(string directory)
        {
            var status = _boot!.MakeDirectory(directory);
            return status == Status.AlreadyExists ? Status.Ok : status;
        }

        // Status.NotFound when no whole system is there.
        private Status Read(string place, out StoredSystem? system)
        {
            system = null;
            var status = ReadFile(place + "/" + ConfigName, MaxConfigBytes, out var config);
            if (status != Status.Ok)
                return status;
            if (!TryFindDirectory(config, out var directory))
                return Status.InvalidArgument;
            status = ReadFile(place + "/" + HeaderName, PackageHeader.MaxTextBytes, out var text);
            if (status is not (Status.Ok or Status.NotFound or Status.InvalidArgument))
                return status;
            var header = text.Length == 0 ? null : PackageHeader.Read(text, _key, out _);
            system = new StoredSystem(directory, header?.Kind == Kind ? header : null);
            return Status.Ok;
        }

        private Status ReadFile(string path, ulong most, out byte[] bytes)
        {
            bytes = Array.Empty<byte>();
            var status = _boot!.OpenFile(path, FileRights.Read, FileCreation.Never, out var file);
            if (status != Status.Ok)
                return status;
            status = file.Length(out var length);
            if (status == Status.Ok && length > most)
                status = Status.InvalidArgument;
            if (status == Status.Ok)
            {
                var read = new byte[(int)length];
                status = file.Read(read, out var count);
                if (status == Status.Ok && count != read.Length)
                    status = Status.DeviceError;
                if (status == Status.Ok)
                    bytes = read;
            }

            file.Close();
            return status;
        }

        // The one directory of /EFI/dotOS that a limine.conf names; empty for none, false for several.
        private static bool TryFindDirectory(byte[] config, out string directory)
        {
            directory = string.Empty;
            var text = new char[config.Length];
            for (var i = 0; i < text.Length; i++)
                text[i] = (char)config[i];
            foreach (var line in new string(text).Split('\n'))
            {
                var start = line.IndexOf(SystemPath);
                if (start < 0)
                    continue;
                start += SystemPath.Length;
                var end = line.IndexOf('/', start);
                var name = end < 0 ? string.Empty : line.Substring(start, end - start);
                if (!FileNames.IsSafe(name) || (directory.Length != 0 && directory != name))
                    return false;
                directory = name;
            }

            return true;
        }

        // What the disk starts, by the loaders that are there.
        private Status Platforms(string place, out List<Platform> platforms, out string problem)
        {
            platforms = new List<Platform>();
            problem = "the boot partition cannot be read";
            foreach (var platform in s_platforms)
            {
                var status = _boot!.Stat(place + "/" + platform.LoaderName, out _);
                if (status == Status.Ok)
                    platforms.Add(platform);
                else if (status != Status.NotFound)
                    return status;
            }

            return platforms.Count == 0 ? Refuse(Status.NotFound, "the boot partition has no boot loader of ours", out problem) : Status.Ok;
        }

        private Status HasLoaders(string place, List<Platform> platforms)
        {
            foreach (var platform in platforms)
            {
                var status = _boot!.Stat(place + "/" + platform.LoaderName, out _);
                if (status != Status.Ok)
                    return status;
            }

            return Status.Ok;
        }

        // FAT ignores case.
        private static bool SameName(string name, string other)
        {
            if (name.Length != other.Length)
                return false;
            for (var i = 0; i < name.Length; i++)
            {
                if (Small(name[i]) != Small(other[i]))
                    return false;
            }

            return true;
        }

        private static char Small(char c) => c >= 'A' && c <= 'Z' ? (char)(c + ('a' - 'A')) : c;

        private static string DirectoryOf(string version) => Systems + "/" + version;

        private static string VersionOf(StoredSystem? system) => system?.Header?.Version.ToString() ?? string.Empty;

        private static Status Refuse(Status status, string why, out string problem)
        {
            problem = why;
            return status;
        }

        /// <summary>An architecture, and what its loader and its directory are called on the disk.</summary>
        private sealed class Platform
        {
            public Platform(string architecture, string loaderName, string directoryName)
            {
                Architecture = architecture;
                LoaderName = loaderName;
                DirectoryName = directoryName;
            }

            public string Architecture { get; }

            public string LoaderName { get; }

            public string DirectoryName { get; }
        }

        private sealed class Target
        {
            public Target(PackageFile file, string path)
            {
                File = file;
                Path = path;
            }

            public PackageFile File { get; }

            public string Path { get; }
        }

        private sealed class StoredSystem
        {
            public StoredSystem(string directory, PackageHeader? header)
            {
                Directory = directory;
                Header = header;
            }

            /// <summary>In <c>/EFI/dotOS</c>; empty when its files are elsewhere.</summary>
            public string Directory { get; }

            /// <summary>Of the package that it came in; null for the one that the disk was written with.</summary>
            public PackageHeader? Header { get; }
        }
    }
}
