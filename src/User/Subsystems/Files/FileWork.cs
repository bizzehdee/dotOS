#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Subsystems;

namespace DotOS.FilesSubsystem
{
    /// <summary>
    /// Copying, moving and removing files and whole folders (#99), in the directory <c>/</c>. Each gives a sentence for the person. A copy has another name until all of it is
    /// there, and what it replaces stays until then: whoever stops it, or pulls the disk, loses nothing. What is done is on the disk. Tested on the host.
    /// </summary>
    internal sealed class FileWork
    {
        public const int MostEntries = 16384;
        private const int PieceBytes = 64 * 1024;
        private const Status Stopped = Status.TimedOut;     // no call of a file gives that
        private const string Partial = ".copying";
        private const string Replaced = ".replaced";

        private readonly OpenedDirectory _files;
        private volatile bool _isStopped;
        private volatile string _progress = string.Empty;

        public FileWork(OpenedDirectory files) => _files = files;

        /// <summary>What it is doing now, for the person. Any thread may read it.</summary>
        public string Progress => _progress;

        /// <summary>It ends soon, and what it had copied goes. For any thread.</summary>
        public void Stop() => _isStopped = true;

        /// <summary>Before the next one.</summary>
        public void Reset()
        {
            _isStopped = false;
            _progress = string.Empty;
        }

        /// <param name="to">Where it is then; there is nothing yet, unless <paramref name="replaces"/> says so, for a file by a file.</param>
        public string Copy(string from, string to, bool replaces)
        {
            var status = CopyTo(from, to, replaces, out var problem);
            return status == Status.Ok ? "Copied " + FilePath.NameIn(to) + "." : problem;
        }

        /// <param name="to">As for <see cref="Copy"/>.</param>
        public string Move(string from, string to, bool replaces)
        {
            var name = FilePath.NameIn(to);
            if (FilePath.VolumeOf(from) == FilePath.VolumeOf(to))
            {
                var status = PutInPlace(from, to, replaces);
                if (status == Status.Ok)
                    status = _files.Flush();
                return status == Status.Ok ? "Moved " + name + "." : status == Status.InvalidArgument ? name + " cannot be moved there." : Describe(name, status);
            }

            if (CopyTo(from, to, replaces, out var problem) != Status.Ok)
                return problem;
            _progress = "Removing it from where it was…";
            // There are two now, so it is not stopped any more.
            var removed = RemoveAll(from, mayStop: false, out var failed);
            return removed == Status.Ok ? "Moved " + name + "." : name + " was copied, but not all of it was removed from where it was. " + Describe(FilePath.NameIn(failed), removed);
        }

        public string Remove(string path)
        {
            _progress = "Removing…";
            var status = RemoveAll(path, mayStop: true, out var failed);
            return status == Status.Ok ? "Removed " + FilePath.NameIn(path) + "." : status == Stopped ? "Stopped. Some of it is removed."
                : Describe(FilePath.NameIn(failed), status);
        }

        public string Rename(string path, string name)
        {
            var to = FilePath.Join(FilePath.DirectoryOf(path), name);
            var status = IsName(name) ? _files.Rename(path, to) : Status.InvalidArgument;
            if (status == Status.Ok)
                status = _files.Flush();
            return status == Status.Ok ? "It is called " + name + " now." : Describe(name, status);
        }

        public string MakeDirectory(string directory, string name)
        {
            var status = IsName(name) ? _files.MakeDirectory(FilePath.Join(directory, name)) : Status.InvalidArgument;
            if (status == Status.Ok)
                status = _files.Flush();
            return status == Status.Ok ? "Made " + name + "." : Describe(name, status);
        }

        /// <summary>A name that is free in the directory: this one, or with a number.</summary>
        public string FreeName(string directory, string name)
        {
            var dot = name.LastIndexOf('.');
            if (dot <= 0)
                dot = name.Length;
            var free = name;
            for (var number = 2; _files.Stat(FilePath.Join(directory, free), out _) == Status.Ok; number++)
                free = name.Substring(0, dot) + " (" + number.ToString() + ")" + name.Substring(dot);
            return free;
        }

        internal static bool IsName(string name) => name.Length != 0 && name != "." && name != ".." && !name.Contains('/') && !name.Contains('\\');

        private static string Describe(string name, Status status) => status switch
        {
            Stopped => "Stopped. Nothing was changed.",
            Status.NotFound => name + " is not there any more.",
            Status.AlreadyExists => "There is " + name + " already.",
            Status.MissingRights => name + " may not be changed: it is the system's, or its disk can only be read.",
            Status.NoSpace => "The disk is full.",
            Status.InvalidArgument => name + " is not a name for this disk.",
            Status.DeviceRemoved or Status.PeerDied => "The disk is gone.",
            Status.QuotaExceeded => "There are too many files in it for one go.",
            _ => name + " failed (" + ((ulong)status).ToString() + ").",
        };

        private Status CopyTo(string from, string to, bool replaces, out string problem)
        {
            _progress = "Looking at what there is…";
            var failed = from;
            var status = Collect(from, out var entries, ref failed);
            ulong total = 0;
            foreach (var entry in entries)
                total += entry.Length;
            var directory = FilePath.DirectoryOf(to);
            var part = FilePath.Join(directory, FreeName(directory, FilePath.NameIn(to) + Partial));
            ulong done = 0;
            var made = 0;
            for (; status == Status.Ok && made < entries.Count; made++)
            {
                var entry = entries[made];
                failed = from + entry.Path;
                status = _isStopped ? Stopped : entry.IsDirectory ? _files.MakeDirectory(part + entry.Path) : CopyFile(from + entry.Path, part + entry.Path, ref done, total);
                if (status != Status.Ok)
                    break;
            }

            // On the disk before anything that it replaces goes, or what it was moved from.
            if (status == Status.Ok)
                status = _files.Flush();
            if (status == Status.Ok)
            {
                failed = to;
                status = PutInPlace(part, to, replaces);
            }

            if (status == Status.Ok)
                status = _files.Flush();
            problem = Describe(FilePath.NameIn(failed), status);
            if (status == Status.Ok)
                return status;
            // Also the one at which it failed; what is not there does not matter.
            for (var i = Math.Min(made, entries.Count - 1); i >= 0; i--)
                _files.Remove(part + entries[i].Path);
            return status;
        }

        private Status CopyFile(string from, string to, ref ulong done, ulong total)
        {
            var status = _files.OpenFile(from, FileRights.Read, FileCreation.Never, out var source);
            if (status != Status.Ok)
                return status;
            status = _files.OpenFile(to, FileRights.Write, FileCreation.Always, out var target);
            if (status != Status.Ok)
            {
                source.Close();
                return status;
            }

            var bytes = new byte[PieceBytes];
            while (status == Status.Ok)
            {
                _progress = "Copying " + FilePath.NameIn(from) + (total == 0 ? "…" : ", " + (Math.Min(done, total) * 100 / total).ToString() + " % of all");
                status = source.Read(bytes, out var read);
                if (status != Status.Ok || read == 0)
                    break;
                status = _isStopped ? Stopped : target.Write(bytes.AsSpan(0, read));
                done += (ulong)read;
            }

            source.Close();
            target.Close();
            return status;
        }

        // Within one volume. What is replaced has another name for a moment, and comes back when this fails.
        private Status PutInPlace(string from, string to, bool replaces)
        {
            if (!replaces)
                return _files.Rename(from, to);
            var directory = FilePath.DirectoryOf(to);
            var aside = FilePath.Join(directory, FreeName(directory, FilePath.NameIn(to) + Replaced));
            var status = _files.Rename(to, aside);
            if (status != Status.Ok)
                return status;
            status = _files.Rename(from, to);
            if (status != Status.Ok)
            {
                _files.Rename(aside, to);
                return status;
            }

            return _files.Remove(aside);
        }

        private Status RemoveAll(string path, bool mayStop, out string failed)
        {
            failed = path;
            var status = Collect(path, out var entries, ref failed);
            // What is in a directory comes after it.
            for (var i = entries.Count - 1; status == Status.Ok && i >= 0; i--)
            {
                failed = path + entries[i].Path;
                status = mayStop && _isStopped ? Stopped : _files.Remove(failed);
            }

            var flushed = _files.Flush();
            return status == Status.Ok ? flushed : status;
        }

        // It and all that is in it, before anything is made: a copy into itself then has an end.
        private Status Collect(string path, out List<Entry> entries, ref string failed)
        {
            entries = new List<Entry>();
            var status = _files.Stat(path, out var top);
            if (status != Status.Ok)
                return status;
            entries.Add(new Entry(string.Empty, top.IsDirectory, top.IsDirectory ? 0 : top.Length));
            for (var i = 0; i < entries.Count; i++)
            {
                if (!entries[i].IsDirectory)
                    continue;
                failed = path + entries[i].Path;
                status = _files.OpenDirectory(failed, FileRights.Read, out var directory);
                if (status != Status.Ok)
                    return status;
                ulong position = 0;
                while (!_isStopped && entries.Count <= MostEntries && (status = directory.Next(ref position, out var found)) == Status.Ok)
                    entries.Add(new Entry(entries[i].Path + "/" + found.Name, found.IsDirectory, found.IsDirectory ? 0 : found.Length));
                directory.Close();
                if (_isStopped)
                    return Stopped;
                if (entries.Count > MostEntries)
                    return Status.QuotaExceeded;
                if (status != Status.NotFound)
                    return status;
            }

            return Status.Ok;
        }

        private sealed class Entry
        {
            public Entry(string path, bool isDirectory, ulong length)
            {
                Path = path;
                IsDirectory = isDirectory;
                Length = length;
            }

            /// <summary>From what is copied or removed: empty for that itself, else with a <c>/</c> in front.</summary>
            public string Path { get; }

            public bool IsDirectory { get; }

            public ulong Length { get; }
        }
    }
}
