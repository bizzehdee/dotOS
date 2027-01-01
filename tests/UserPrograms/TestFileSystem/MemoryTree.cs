#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.Tests.TestFileSystem
{
    /// <summary>
    /// <see cref="IFileSystemDriver"/> over memory (#75), for the guest's test driver and the host's tests of the FileSystem subsystem. Names
    /// keep their case and are found without it, as on FAT. For one call at a time.
    /// </summary>
    public class MemoryTree : IFileSystemDriver
    {
        private const uint MaxRequestBytes = 64 * 1024;

        private readonly Dictionary<ulong, Node> _nodes = new Dictionary<ulong, Node>();
        private readonly ulong _capacity;
        private ulong _lastNode = IFileSystemDriver.RootNode;
        private ulong _lastOrder;
        private ulong _used;

        public MemoryTree(ulong capacity)
        {
            _capacity = capacity;
            Root = new Node(IFileSystemDriver.RootNode, isDirectory: true) { Holds = 1, Links = 1 };
            _nodes.Add(Root.Id, Root);
        }

        public string Label { get; set; } = "memory";

        public bool IsReadOnly { get; set; }

        public Node Root { get; }

        /// <summary>Holds that were given and not released, for a test that none is lost.</summary>
        public int Held
        {
            get
            {
                var held = -1;                      // the root's own
                foreach (var node in _nodes.Values)
                    held += node.Holds;
                return held;
            }
        }

        /// <summary>Files and directories, with those that are removed and still held.</summary>
        public int Count => _nodes.Count;

        public virtual Status Describe(out string format, out string label, out ulong totalBytes, out ulong freeBytes, out uint maxBytes, out bool isReadOnly)
        {
            format = "memory";
            label = Label;
            totalBytes = _capacity;
            freeBytes = _capacity - _used;
            maxBytes = MaxRequestBytes;
            isReadOnly = IsReadOnly;
            return Status.Ok;
        }

        public virtual Status Lookup(ulong directory, string name, out ulong node)
        {
            node = 0;
            if (!_nodes.TryGetValue(directory, out var from))
                return Status.InvalidArgument;
            if (name.Length != 0)
            {
                if (!from.IsDirectory)
                    return Status.WrongType;
                var entry = from.Find(name);
                if (entry == null)
                    return Status.NotFound;
                from = entry.Node;
            }

            from.Holds++;
            node = from.Id;
            return Status.Ok;
        }

        public virtual Status Create(ulong directory, string name, bool isDirectory, ulong time, out ulong node)
        {
            node = 0;
            var status = ForChange(directory, name, out var into);
            if (status != Status.Ok)
                return status;
            if (into!.Find(name) != null)
                return Status.AlreadyExists;
            var created = new Node(++_lastNode, isDirectory) { Holds = 1, Created = time, Modified = time };
            _nodes.Add(created.Id, created);
            Link(into, name, created);
            into.Modified = time;
            node = created.Id;
            return Status.Ok;
        }

        public virtual Status Release(ulong node)
        {
            if (!_nodes.TryGetValue(node, out var found) || found.Holds == 0)
                return Status.InvalidArgument;
            found.Holds--;
            Drop(found);
            return Status.Ok;
        }

        public virtual Status GetAttributes(ulong node, out bool isDirectory, out ulong length, out ulong created, out ulong modified)
        {
            isDirectory = false;
            length = created = modified = 0;
            if (!_nodes.TryGetValue(node, out var found))
                return Status.InvalidArgument;
            isDirectory = found.IsDirectory;
            length = (ulong)found.Data.Length;
            created = found.Created;
            modified = found.Modified;
            return Status.Ok;
        }

        public virtual Status Read(ulong node, ulong offset, uint count, MemoryObject buffer, out MemoryObject filled, out uint read)
        {
            uint got = 0;
            var status = WithBuffer(node, count, buffer, out filled, (file, pages) =>
            {
                var length = (ulong)file.Data.Length;
                if (offset >= length)
                    return Status.Ok;
                got = length - offset < count ? (uint)(length - offset) : count;
                return pages.Write(0, new ReadOnlySpan<byte>(file.Data).Slice((int)offset, (int)got));
            });
            read = status == Status.Ok ? got : 0;
            return status;
        }

        public virtual Status Write(ulong node, ulong offset, uint count, MemoryObject buffer, ulong time, out MemoryObject returned, out ulong writtenAt)
        {
            ulong at = 0;
            var status = WithBuffer(node, count, buffer, out returned, (file, pages) =>
            {
                if (IsReadOnly)
                    return Status.MissingRights;
                at = offset == IFileSystemDriver.AtEnd ? (ulong)file.Data.Length : offset;
                if (count == 0)
                    return Status.Ok;
                if (at > _capacity)
                    return Status.NoSpace;
                if (at + count > (ulong)file.Data.Length)
                {
                    var resized = Resize(file, at + count);
                    if (resized != Status.Ok)
                        return resized;
                }

                file.Modified = time;
                return pages.Read(0, new Span<byte>(file.Data).Slice((int)at, (int)count));
            });
            writtenAt = at;
            return status;
        }

        public virtual Status SetLength(ulong node, ulong length, ulong time)
        {
            if (!_nodes.TryGetValue(node, out var file))
                return Status.InvalidArgument;
            if (file.IsDirectory)
                return Status.WrongType;
            var status = IsReadOnly ? Status.MissingRights : Resize(file, length);
            if (status == Status.Ok)
                file.Modified = time;
            return status;
        }

        public virtual Status ReadDirectory(ulong node, ulong position, out ulong next, out string name, out bool isDirectory, out ulong length, out ulong modified)
        {
            next = length = modified = 0;
            name = string.Empty;
            isDirectory = false;
            if (!_nodes.TryGetValue(node, out var directory))
                return Status.InvalidArgument;
            if (!directory.IsDirectory)
                return Status.WrongType;
            foreach (var entry in directory.Entries)
            {
                if (entry.Order <= position)
                    continue;
                next = entry.Order;
                name = entry.Name;
                isDirectory = entry.Node.IsDirectory;
                length = (ulong)entry.Node.Data.Length;
                modified = entry.Node.Modified;
                return Status.Ok;
            }

            return Status.NotFound;
        }

        public virtual Status Remove(ulong directory, string name)
        {
            var status = ForChange(directory, name, out var from);
            var entry = status == Status.Ok ? from!.Find(name) : null;
            if (entry == null)
                return status == Status.Ok ? Status.NotFound : status;
            if (entry.Node.Entries.Count != 0)
                return Status.NotEmpty;
            from!.Entries.Remove(entry);
            entry.Node.Links--;
            Drop(entry.Node);
            return Status.Ok;
        }

        public virtual Status Rename(ulong directory, string name, ulong newDirectory, string newName)
        {
            var status = ForChange(directory, name, out var from);
            Node? into = null;
            if (status == Status.Ok)
                status = ForChange(newDirectory, newName, out into);
            if (status != Status.Ok)
                return status;
            var entry = from!.Find(name);
            if (entry == null)
                return Status.NotFound;
            var other = into!.Find(newName);
            if (other != null && other != entry)
                return Status.AlreadyExists;
            if (IsWithin(into, entry.Node))
                return Status.InvalidArgument;
            from.Entries.Remove(entry);
            entry.Node.Links--;
            Link(into, newName, entry.Node);
            return Status.Ok;
        }

        public virtual Status Exchange(ulong directory, string name, string otherName)
        {
            var status = ForChange(directory, name, out var within);
            if (status != Status.Ok)
                return status;
            var (one, other) = (within!.Find(name), within.Find(otherName));
            if (one == null || other == null)
                return Status.NotFound;
            if (!one.Node.IsDirectory || !other.Node.IsDirectory)
                return Status.WrongType;
            if (one == other)
                return Status.Ok;
            within.Entries[within.Entries.IndexOf(one)] = new Entry(one.Name, other.Node, one.Order);
            within.Entries[within.Entries.IndexOf(other)] = new Entry(other.Name, one.Node, other.Order);
            return Status.Ok;
        }

        public virtual Status Flush() => Status.Ok;

        /// <summary>For whoever fills a tree from a volume.</summary>
        public Node Add(Node directory, string name, bool isDirectory, byte[] data, ulong created, ulong modified)
        {
            var node = new Node(++_lastNode, isDirectory) { Data = data, Created = created, Modified = modified };
            _nodes.Add(node.Id, node);
            _used += (ulong)data.Length;
            Link(directory, name, node);
            return node;
        }

        private void Link(Node directory, string name, Node node)
        {
            node.Links++;
            directory.Entries.Add(new Entry(name, node, ++_lastOrder));
        }

        private void Drop(Node node)
        {
            if (node.Holds != 0 || node.Links != 0)
                return;
            _nodes.Remove(node.Id);
            _used -= (ulong)node.Data.Length;
        }

        private Status ForChange(ulong directory, string name, out Node? node)
        {
            if (!_nodes.TryGetValue(directory, out node))
                return Status.InvalidArgument;
            if (!node.IsDirectory)
                return Status.WrongType;
            if (IsReadOnly)
                return Status.MissingRights;
            // A removed directory takes nothing in.
            return node.Links == 0 ? Status.NotFound : name.Length == 0 ? Status.InvalidArgument : Status.Ok;
        }

        private static bool IsWithin(Node node, Node directory)
        {
            if (node == directory)
                return true;
            foreach (var entry in directory.Entries)
            {
                if (IsWithin(node, entry.Node))
                    return true;
            }

            return false;
        }

        private Status Resize(Node file, ulong length)
        {
            var now = (ulong)file.Data.Length;
            if (length > now && length - now > _capacity - _used)
                return Status.NoSpace;
            var data = new byte[(int)length];
            new ReadOnlySpan<byte>(file.Data).Slice(0, (int)(length < now ? length : now)).CopyTo(data);
            file.Data = data;
            _used = _used - now + length;
            return Status.Ok;
        }

        private Status WithBuffer(ulong node, uint count, MemoryObject buffer, out MemoryObject returned, Func<Node, PageBuffer, Status> action)
        {
            returned = default;
            var pages = PageBuffer.Open(buffer, out var status);
            if (pages == null)
            {
                if (buffer.IsValid)
                    buffer.Close();
                return status;
            }

            status = !_nodes.TryGetValue(node, out var file) || count > MaxRequestBytes || count > pages.Length ? Status.InvalidArgument
                : file.IsDirectory ? Status.WrongType : action(file, pages);
            returned = pages.Detach();
            IpcServer.ReleaseAfterReply(returned.Handle);
            return status;
        }

        /// <summary>A file or directory.</summary>
        public sealed class Node
        {
            internal Node(ulong id, bool isDirectory)
            {
                Id = id;
                IsDirectory = isDirectory;
            }

            public ulong Id { get; }

            public bool IsDirectory { get; }

            public byte[] Data { get; internal set; } = new byte[0];

            public List<Entry> Entries { get; } = new List<Entry>();

            public ulong Created { get; internal set; }

            public ulong Modified { get; internal set; }

            internal int Holds { get; set; }

            /// <summary>Whether a directory has it: 0 or 1.</summary>
            internal int Links { get; set; }

            internal Entry? Find(string name)
            {
                foreach (var entry in Entries)
                {
                    if (entry.Name.ToLowerInvariant() == name.ToLowerInvariant())
                        return entry;
                }

                return null;
            }
        }

        public sealed class Entry
        {
            internal Entry(string name, Node node, ulong order)
            {
                Name = name;
                Node = node;
                Order = order;
            }

            public string Name { get; }

            public Node Node { get; }

            internal ulong Order { get; }
        }
    }
}
