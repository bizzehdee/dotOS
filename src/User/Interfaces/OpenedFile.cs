using System;
using System.Threading;
using DotOS.Abi;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Interfaces
{
    /// <summary>Tries again while others keep a volume busy (#75).</summary>
    public static class FileCalls
    {
        private const int ShortWaits = 10;

        public static Status UntilNotBusy(Func<Status> call)
        {
            for (var tries = 0; ; tries++)
            {
                var status = call();
                if (status != Status.WouldBlock)
                    return status;
                if (tries < ShortWaits)
                    Thread.Sleep(1);
                else
                    Thread.Sleep(10);
            }
        }
    }

    /// <summary>
    /// A client's open directory (#75): <see cref="IFileSystem"/> with sessions as objects. Its methods wait while others keep the volume
    /// busy.
    /// </summary>
    public sealed class OpenedDirectory
    {
        private readonly Endpoint _session;
        private readonly FileSystemProxy _files;

        /// <param name="session">A capability to a directory, which this takes over.</param>
        public OpenedDirectory(Endpoint session)
        {
            _session = session;
            _files = new FileSystemProxy(session);
        }

        /// <summary>The capability, to give to somebody else.</summary>
        public Endpoint Session => _session;

        /// <summary><see cref="Status.WrongType"/> when it is a directory.</summary>
        public Status OpenFile(string path, FileRights rights, FileCreation creation, out OpenedFile file)
        {
            file = null;
            var status = Open(path, rights, creation, out var session, out var isDirectory);
            if (status == Status.Ok && isDirectory)
                status = Status.WrongType;
            uint most = 0;
            if (status == Status.Ok)
                status = new FileSystemProxy(session).MaxBytes(out most);
            if (status == Status.Ok)
                file = new OpenedFile(session, most);
            else
                End(session);
            return status;
        }

        /// <summary><see cref="Status.WrongType"/> when it is a file.</summary>
        public Status OpenDirectory(string path, FileRights rights, out OpenedDirectory directory)
        {
            directory = null;
            var status = Open(path, rights, FileCreation.Never, out var session, out var isDirectory);
            if (status == Status.Ok && !isDirectory)
                status = Status.WrongType;
            if (status == Status.Ok)
                directory = new OpenedDirectory(session);
            else
                End(session);
            return status;
        }

        /// <summary>See <see cref="IFileSystem.OpenNames"/>.</summary>
        public Status OpenNames(string first, FileRights firstRights, string second, FileRights secondRights, out OpenedDirectory names)
        {
            var status = _files.OpenNames(first, firstRights, second, secondRights, out var session);
            names = status == Status.Ok ? new OpenedDirectory(session) : null;
            return status;
        }

        /// <summary>See <see cref="IFileSystem.NamedPath"/>.</summary>
        public Status NamedPath(string name, out string path) => _files.NamedPath(name, out path);

        public Status MakeDirectory(string path) => FileCalls.UntilNotBusy(() => _files.MakeDirectory(path));

        public Status Remove(string path) => FileCalls.UntilNotBusy(() => _files.Remove(path));

        public Status Rename(string path, string newPath) => FileCalls.UntilNotBusy(() => _files.Rename(path, newPath));

        /// <summary>See <see cref="IFileSystem.Exchange"/>.</summary>
        public Status Exchange(string path, string otherPath) => FileCalls.UntilNotBusy(() => _files.Exchange(path, otherPath));

        public Status Stat(string path, out FileEntry entry)
        {
            var found = new FileEntry { Name = path };
            var status = FileCalls.UntilNotBusy(() =>
            {
                var result = _files.Stat(path, out var isDirectory, out var length, out var created, out var modified);
                found.IsDirectory = isDirectory;
                found.Length = length;
                found.Created = created;
                found.Modified = modified;
                return result;
            });
            entry = status == Status.Ok ? found : null;
            return status;
        }

        /// <summary>
        /// The next entry; <paramref name="position"/> is 0 to begin and then as this leaves it. <see cref="Status.NotFound"/> past the last.
        /// </summary>
        public Status Next(ref ulong position, out FileEntry entry)
        {
            var found = new FileEntry();
            var at = position;
            ulong next = 0;
            var status = FileCalls.UntilNotBusy(() =>
            {
                var result = _files.ReadDirectory(at, out next, out var name, out var isDirectory, out var length, out var modified);
                found.Name = name;
                found.IsDirectory = isDirectory;
                found.Length = length;
                found.Modified = modified;
                return result;
            });
            entry = status == Status.Ok ? found : null;
            if (status == Status.Ok)
                position = next;
            return status;
        }

        /// <summary>See <see cref="IFileSystem.Flush"/>.</summary>
        public Status Flush() => FileCalls.UntilNotBusy(_files.Flush);

        /// <summary>Ends it and everything opened through it.</summary>
        public void Close() => End(_session);

        private Status Open(string path, FileRights rights, FileCreation creation, out Endpoint session, out bool isDirectory)
        {
            Endpoint opened = default;
            var directory = false;
            var status = FileCalls.UntilNotBusy(() => _files.Open(path, rights, creation, out opened, out directory));
            session = opened;
            isDirectory = directory;
            return status;
        }

        internal static void End(Endpoint session)
        {
            if (!session.IsValid)
                return;
            new FileSystemProxy(session).Close();
            session.Close();
        }
    }

    /// <summary>What a directory says of an entry, or a file of itself (#75).</summary>
    public sealed class FileEntry
    {
        public string Name { get; internal set; } = string.Empty;

        public bool IsDirectory { get; internal set; }

        public ulong Length { get; internal set; }

        /// <summary>Nanoseconds since 1970 in UTC, 0 when unknown; an entry of a listing does not say when it was made.</summary>
        public ulong Created { get; internal set; }

        public ulong Modified { get; internal set; }
    }

    /// <summary>
    /// A client's open file (#75), with a position that reads and writes move on. For one thread at a time. Its methods wait while others
    /// keep the volume busy.
    /// </summary>
    public sealed class OpenedFile
    {
        private const uint BufferBytes = 64 * 1024;

        private readonly Endpoint _session;
        private readonly FileSystemProxy _file;
        private readonly int _most;
        private PageBuffer _buffer;             // made when it is first needed, and lost when a driver dies with it

        internal OpenedFile(Endpoint session, uint mostBytes)
        {
            _session = session;
            _file = new FileSystemProxy(session);
            _most = (int)(mostBytes < BufferBytes ? mostBytes : BufferBytes);
        }

        /// <summary>A file that somebody else opened and passed on, which this takes over; <see cref="Status.WrongType"/> when it is a directory.</summary>
        public static Status From(Endpoint session, out OpenedFile file)
        {
            file = null;
            var passed = new FileSystemProxy(session);
            var isDirectory = false;
            uint most = 0;
            var status = FileCalls.UntilNotBusy(() => passed.Stat(string.Empty, out isDirectory, out _, out _, out _));
            if (status == Status.Ok)
                status = isDirectory ? Status.WrongType : passed.MaxBytes(out most);
            if (status == Status.Ok)
                file = new OpenedFile(session, most);
            return status;
        }

        /// <summary>The capability, to give to somebody else.</summary>
        public Endpoint Session => _session;

        /// <summary>Where the next read or write begins; it may be past the file's end.</summary>
        public ulong Position { get; private set; }

        public void Seek(ulong position) => Position = position;

        public Status Length(out ulong length)
        {
            ulong found = 0;
            var status = FileCalls.UntilNotBusy(() => _file.Stat(string.Empty, out _, out found, out _, out _));
            length = found;
            return status;
        }

        /// <summary>
        /// Fills <paramref name="into"/> as far as the file goes, and says how far; 0 at its end. After anything but Ok,
        /// <paramref name="read"/> bytes were read before it went wrong.
        /// </summary>
        public Status Read(Span<byte> into, out int read)
        {
            read = 0;
            while (read < into.Length)
            {
                var count = into.Length - read < _most ? into.Length - read : _most;
                uint got = 0;
                var status = Move(memory =>
                {
                    var result = _file.Read(Position, (uint)count, memory, out var filled, out got);
                    return new Moved(result, filled);
                });
                if (status == Status.Ok && got > 0)
                    status = _buffer.Read(0, into.Slice(read, (int)got));
                if (status != Status.Ok)
                    return status;
                read += (int)got;
                Position += got;
                if (got < count)
                    return Status.Ok;
            }

            return Status.Ok;
        }

        /// <summary>Writes all of <paramref name="from"/>. After anything but Ok an unknown part of it was written.</summary>
        public Status Write(ReadOnlySpan<byte> from) => Write(from, isAtEnd: false);

        /// <summary>
        /// Writes it at the file's end, wherever that is by then, and goes there. What fits in one request (<see cref="IFileSystem.MaxBytes"/>,
        /// at most 64 KiB) is not torn apart by others who append.
        /// </summary>
        public Status Append(ReadOnlySpan<byte> from) => Write(from, isAtEnd: true);

        public Status SetLength(ulong length) => FileCalls.UntilNotBusy(() => _file.SetLength(length));

        /// <summary>See <see cref="IFileSystem.Flush"/>.</summary>
        public Status Flush() => FileCalls.UntilNotBusy(_file.Flush);

        public void Close()
        {
            _buffer?.Close();
            _buffer = null;
            OpenedDirectory.End(_session);
        }

        /// <summary>Gives up this capability and leaves the file open for whoever else has one.</summary>
        public void Leave()
        {
            _buffer?.Close();
            _buffer = null;
            _session.Close();
        }

        private Status Write(ReadOnlySpan<byte> from, bool isAtEnd)
        {
            for (var done = 0; done < from.Length;)
            {
                var count = from.Length - done < _most ? from.Length - done : _most;
                var status = Prepare();
                if (status == Status.Ok)
                    status = _buffer.Write(0, from.Slice(done, count));
                if (status != Status.Ok)
                    return status;
                ulong at = 0;
                status = Move(memory =>
                {
                    var result = _file.Write(isAtEnd ? IFileSystem.AtEnd : Position, (uint)count, memory, out var returned, out at);
                    return new Moved(result, returned);
                });
                if (status != Status.Ok)
                    return status;
                done += count;
                Position = at + (ulong)count;
            }

            return Status.Ok;
        }

        private Status Prepare()
        {
            var status = Status.Ok;
            _buffer ??= PageBuffer.Allocate((_most + PageBuffer.PageBytes - 1) / PageBuffer.PageBytes, out status);
            return status;
        }

        // A request with the buffer, which goes away with it and comes back.
        private Status Move(Func<MemoryObject, Moved> request)
        {
            var status = Prepare();
            if (status != Status.Ok)
                return status;
            return FileCalls.UntilNotBusy(() =>
            {
                if (_buffer == null)
                    return Status.QuotaExceeded;
                var memory = _buffer.Detach();
                _buffer = null;
                var moved = request(memory);
                // It never left when FileSystem could not pay for it.
                _buffer = PageBuffer.Open(moved.Memory.IsValid ? moved.Memory : memory, out _);
                return moved.Status;
            });
        }

        private readonly struct Moved
        {
            public Moved(Status status, MemoryObject memory)
            {
                Status = status;
                Memory = memory;
            }

            public Status Status { get; }

            public MemoryObject Memory { get; }
        }
    }
}
