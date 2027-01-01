#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.Drivers.Fs.RamFs
{
    /// <summary>
    /// A ustar archive as a read-only volume (#76; POSIX.1-2008, pax "ustar Interchange Format"). Its members are found once, when it is
    /// opened; what they contain stays where it is. The archive is untrusted: with anything wrong in it, it is refused whole.
    /// </summary>
    internal sealed class ArchiveVolume : IServedVolume
    {
        private const int HeaderBytes = 512;
        private const int NameBytes = 100;
        private const int SizeAt = 124;
        private const int TimeAt = 136;
        private const int NumberBytes = 12;
        private const int ChecksumAt = 148;
        private const int ChecksumBytes = 8;
        private const int TypeAt = 156;
        private const int MagicAt = 257;
        private const int PrefixAt = 345;
        private const int PrefixBytes = 155;
        private const int MostNodes = 16384;
        private const int MostDepth = 32;
        private const uint MaxRequestBytes = 128 * 1024;
        private const ulong Second = 1_000_000_000;

        private readonly VolumeBytes _volume;
        private readonly List<Node> _nodes = new List<Node>();      // by number, from 1
        private readonly byte[] _scratch = new byte[64 * 1024];

        private ArchiveVolume(VolumeBytes volume)
        {
            _volume = volume;
            Add(null, string.Empty, isDirectory: true);
        }

        public bool HasChanges => false;

        public static ArchiveVolume? Open(VolumeBytes volume, out Status status)
        {
            var archive = new ArchiveVolume(volume);
            status = archive.ReadMembers();
            return status == Status.Ok ? archive : null;
        }

        public Status WriteBack() => Status.Ok;

        public Status Finish() => Status.Ok;

        public Status Describe(out string format, out string label, out ulong totalBytes, out ulong freeBytes, out uint maxBytes, out bool isReadOnly)
        {
            format = "ustar";
            label = string.Empty;
            totalBytes = _volume.Length;
            freeBytes = 0;
            maxBytes = MaxRequestBytes;
            isReadOnly = true;
            return Status.Ok;
        }

        public Status Lookup(ulong directory, string name, out ulong node)
        {
            node = 0;
            var from = Get(directory);
            if (from == null)
                return Status.InvalidArgument;
            if (name.Length != 0)
            {
                if (!from.IsDirectory)
                    return Status.WrongType;
                from = from.Find(name);
                if (from == null)
                    return Status.NotFound;
            }

            node = from.Number;
            return Status.Ok;
        }

        // Nothing here ever goes.
        public Status Release(ulong node) => Get(node) == null ? Status.InvalidArgument : Status.Ok;

        public Status GetAttributes(ulong node, out bool isDirectory, out ulong length, out ulong created, out ulong modified)
        {
            var found = Get(node);
            isDirectory = found != null && found.IsDirectory;
            length = found?.Length ?? 0;
            created = modified = found?.Modified ?? 0;
            return found == null ? Status.InvalidArgument : Status.Ok;
        }

        public Status Read(ulong node, ulong offset, uint count, MemoryObject buffer, out MemoryObject filled, out uint read)
        {
            read = 0;
            filled = default;
            var pages = PageBuffer.Open(buffer, out var status);
            if (pages == null)
            {
                if (buffer.IsValid)
                    buffer.Close();
                return status;
            }

            var file = Get(node);
            status = file == null || count > MaxRequestBytes || count > (uint)pages.Length ? Status.InvalidArgument : file.IsDirectory ? Status.WrongType : Status.Ok;
            var left = status != Status.Ok || offset >= file!.Length ? 0 : file.Length - offset < count ? (uint)(file.Length - offset) : count;
            for (uint done = 0; status == Status.Ok && done < left;)
            {
                var piece = left - done < (uint)_scratch.Length ? (int)(left - done) : _scratch.Length;
                status = _volume.Read(file!.At + offset + done, _scratch.AsSpan(0, piece));
                if (status == Status.Ok)
                    status = pages.Write((int)done, _scratch.AsSpan(0, piece));
                done += (uint)piece;
            }

            read = status == Status.Ok ? left : 0;
            filled = pages.Detach();
            IpcServer.ReleaseAfterReply(filled.Handle);
            return status;
        }

        public Status ReadDirectory(ulong node, ulong position, out ulong next, out string name, out bool isDirectory, out ulong length, out ulong modified)
        {
            next = length = modified = 0;
            name = string.Empty;
            isDirectory = false;
            var directory = Get(node);
            if (directory == null)
                return Status.InvalidArgument;
            if (!directory.IsDirectory)
                return Status.WrongType;
            if (position >= (ulong)directory.Entries.Count)
                return Status.NotFound;
            var entry = directory.Entries[(int)position];
            next = position + 1;
            name = entry.Name;
            isDirectory = entry.IsDirectory;
            length = entry.Length;
            modified = entry.Modified;
            return Status.Ok;
        }

        public Status Create(ulong directory, string name, bool isDirectory, ulong time, out ulong node)
        {
            node = 0;
            return Status.MissingRights;
        }

        public Status Write(ulong node, ulong offset, uint count, MemoryObject buffer, ulong time, out MemoryObject returned, out ulong writtenAt)
        {
            returned = buffer;
            writtenAt = 0;
            if (buffer.IsValid)
                IpcServer.ReleaseAfterReply(buffer.Handle);
            return Status.MissingRights;
        }

        public Status SetLength(ulong node, ulong length, ulong time) => Status.MissingRights;

        public Status Remove(ulong directory, string name) => Status.MissingRights;

        public Status Rename(ulong directory, string name, ulong newDirectory, string newName) => Status.MissingRights;

        public Status Exchange(ulong directory, string name, string otherName) => Status.MissingRights;

        public Status Flush() => Status.Ok;

        private Node? Get(ulong number) => number == 0 || number > (ulong)_nodes.Count ? null : _nodes[(int)number - 1];

        private Node? Add(Node? parent, string name, bool isDirectory)
        {
            if (_nodes.Count == MostNodes)
                return null;
            var node = new Node((ulong)_nodes.Count + 1, name, isDirectory);
            _nodes.Add(node);
            parent?.Add(node);
            return node;
        }

        private Status ReadMembers()
        {
            var header = new byte[HeaderBytes];
            for (ulong at = 0; _volume.Length - at >= HeaderBytes;)
            {
                var status = _volume.Read(at, header);
                if (status != Status.Ok)
                    return status;
                if (IsZero(header))
                    return Status.Ok;
                if (!IsHeader(header) || !ReadNumber(header, SizeAt, NumberBytes, out var size) || !ReadNumber(header, TimeAt, NumberBytes, out var time))
                    return Status.InvalidArgument;
                at += HeaderBytes;
                if (size > _volume.Length - at)
                    return Status.InvalidArgument;
                var type = header[TypeAt];
                // Links and devices are not files, and left out.
                if (type is 0 or (byte)'0' or (byte)'5')
                {
                    var node = AddPath(header, type == (byte)'5');
                    if (node == null)
                        return Status.InvalidArgument;
                    node.Modified = time < ulong.MaxValue / Second ? time * Second : 0;
                    if (!node.IsDirectory)
                    {
                        node.At = at;
                        node.Length = size;
                    }
                }

                size = (size + HeaderBytes - 1) / HeaderBytes * HeaderBytes;
                if (size > _volume.Length - at)
                    return Status.InvalidArgument;
                at += size;
            }

            return Status.Ok;
        }

        // With the directories on the way, which need no members of their own. Null when the path is none, or already a file's.
        private Node? AddPath(byte[] header, bool isDirectory)
        {
            var path = Text(header, PrefixAt, PrefixBytes);
            path = path.Length == 0 ? Text(header, 0, NameBytes) : path + "/" + Text(header, 0, NameBytes);
            var node = _nodes[0];
            var depth = 0;
            for (var start = 0; start < path.Length;)
            {
                var end = start;
                while (end < path.Length && path[end] != '/')
                    end++;
                var name = new string(path.AsSpan(start, end - start));
                var isLast = end >= path.Length - 1;
                start = end + 1;
                if (name == ".")
                    continue;
                if (!IsName(name) || !node!.IsDirectory || ++depth > MostDepth)
                    return null;
                var next = node.Find(name);
                if (isLast && next != null && !(isDirectory && next.IsDirectory))
                    return null;
                node = next ?? Add(node, name, !isLast || isDirectory);
                if (node == null)
                    return null;
            }

            return depth == 0 && !isDirectory ? null : node;
        }

        private static bool IsName(string name)
        {
            if (name.Length is 0 or > IFileSystemDriver.MaxNameLength || name == "..")
                return false;
            foreach (var c in name.AsSpan())
            {
                if (c is < ' ' or > '~')
                    return false;
            }

            return true;
        }

        private static string Text(byte[] header, int at, int most)
        {
            var length = 0;
            while (length < most && header[at + length] != 0)
                length++;
            var characters = new char[length];
            for (var i = 0; i < length; i++)
                characters[i] = (char)header[at + i];
            return new string(characters);
        }

        private static bool IsZero(byte[] header)
        {
            foreach (var b in header)
            {
                if (b != 0)
                    return false;
            }

            return true;
        }

        private static bool IsHeader(byte[] header)
        {
            const string magic = "ustar\0" + "00";
            for (var i = 0; i < magic.Length; i++)
            {
                if (header[MagicAt + i] != magic[i])
                    return false;
            }

            // The sum of the header's bytes, with its own place read as spaces.
            ulong sum = 0;
            for (var i = 0; i < HeaderBytes; i++)
                sum += i >= ChecksumAt && i < ChecksumAt + ChecksumBytes ? ' ' : header[i];
            return ReadNumber(header, ChecksumAt, ChecksumBytes, out var written) && sum == written;
        }

        // Octal digits, perhaps behind spaces, up to a zero, a space or the field's end.
        private static bool ReadNumber(byte[] header, int at, int bytes, out ulong value)
        {
            value = 0;
            var i = 0;
            while (i < bytes && header[at + i] == ' ')
                i++;
            var first = i;
            for (; i < bytes && header[at + i] is >= (byte)'0' and <= (byte)'7'; i++)
                value = value * 8 + (ulong)(header[at + i] - '0');
            return i != first && (i == bytes || header[at + i] is 0 or (byte)' ');
        }

        private sealed class Node
        {
            private readonly Dictionary<string, Node> _byName = new Dictionary<string, Node>();

            public Node(ulong number, string name, bool isDirectory)
            {
                Number = number;
                Name = name;
                IsDirectory = isDirectory;
            }

            public ulong Number { get; }

            public string Name { get; }

            public bool IsDirectory { get; }

            public List<Node> Entries { get; } = new List<Node>();

            public ulong At { get; set; }

            public ulong Length { get; set; }

            public ulong Modified { get; set; }

            public Node? Find(string name) => _byName.TryGetValue(name, out var node) ? node : null;

            public void Add(Node node)
            {
                Entries.Add(node);
                _byName[node.Name] = node;
            }
        }
    }
}
