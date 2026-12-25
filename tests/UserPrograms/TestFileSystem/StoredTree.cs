#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.TestFileSystem
{
    /// <summary>
    /// A <see cref="MemoryTree"/> that a flush writes to a volume as a whole: to the half that does not hold the last one, and then a first
    /// block that says so, so what was flushed stays whole whenever the driver dies.
    /// </summary>
    internal sealed class StoredTree : MemoryTree
    {
        /// <summary>Looking up a name that begins so takes this long.</summary>
        public const string SlowName = "slow";
        private const ulong SlowMilliseconds = 2000;

        private const ulong Magic = 0x3146_5354_5345_5444;
        private const ulong Capacity = 400 * 1024;
        private const uint MostBlocks = 64;
        private const ulong FirstBlock = 8;

        private readonly BlockDeviceProxy _volume;
        private readonly uint _blockBytes;
        private readonly ulong _half;
        private readonly byte[] _image;
        private int _at;
        private ulong _generation;

        private StoredTree(BlockDeviceProxy volume, ulong blocks, uint blockBytes)
            : base(Capacity)
        {
            _volume = volume;
            _blockBytes = blockBytes;
            _half = (blocks - FirstBlock) / 2;
            _image = new byte[(int)(_half * blockBytes)];
        }

        /// <summary>What is on the volume, or an empty tree when nothing is.</summary>
        public static StoredTree? Open(BlockDeviceProxy volume, out Status status)
        {
            status = volume.GetGeometry(out var blocks, out var blockBytes, out _, out var isReadOnly);
            if (status != Status.Ok)
                return null;
            var tree = new StoredTree(volume, blocks, blockBytes);
            var first = new byte[(int)blockBytes];
            status = tree.Move(0, first, first.Length, isWrite: false);
            tree._at = 0;
            if (status != Status.Ok || tree.TakeNumber(first) != Magic)
                return status == Status.Ok ? tree : null;
            tree._generation = tree.TakeNumber(first);
            status = tree.Move(tree.Start, tree._image, tree._image.Length, isWrite: false);
            tree._at = 0;
            if (status == Status.Ok)
                tree.Take(tree.Root);
            tree.IsReadOnly = isReadOnly;
            return status == Status.Ok ? tree : null;
        }

        public override Status Describe(out string format, out string label, out ulong totalBytes, out ulong freeBytes, out uint maxBytes, out bool isReadOnly)
        {
            var status = base.Describe(out format, out label, out totalBytes, out freeBytes, out maxBytes, out isReadOnly);
            format = "test-fs";
            return status;
        }

        public override Status Lookup(ulong directory, string name, out ulong node)
        {
            if (name.StartsWith(SlowName))
                Thread.Sleep(SlowMilliseconds);
            return base.Lookup(directory, name, out node);
        }

        public override Status Flush()
        {
            _at = 0;
            Put(Root);
            _generation++;
            var status = Move(Start, _image, _at, isWrite: true);
            if (status == Status.Ok)
                status = _volume.Barrier();
            if (status == Status.Ok)
            {
                var first = new byte[(int)_blockBytes];
                PutNumber(first, 0, Magic);
                PutNumber(first, 8, _generation);
                status = Move(0, first, first.Length, isWrite: true);
            }

            return status == Status.Ok ? _volume.Flush() : status;
        }

        private ulong Start => FirstBlock + _generation % 2 * _half;

        private void Put(Node directory)
        {
            Put((ulong)directory.Entries.Count);
            foreach (var entry in directory.Entries)
            {
                Put((ulong)entry.Name.Length);
                foreach (var c in entry.Name.AsSpan())
                    Put(c);
                Put(entry.Node.IsDirectory ? 1UL : 0);
                Put(entry.Node.Created);
                Put(entry.Node.Modified);
                Put((ulong)entry.Node.Data.Length);
                foreach (var b in entry.Node.Data)
                    _image[_at++] = b;
                if (entry.Node.IsDirectory)
                    Put(entry.Node);
            }
        }

        private void Take(Node directory)
        {
            for (var count = TakeNumber(_image); count > 0; count--)
            {
                var name = new char[(int)TakeNumber(_image)];
                for (var i = 0; i < name.Length; i++)
                    name[i] = (char)TakeNumber(_image);
                var isDirectory = TakeNumber(_image) != 0;
                var created = TakeNumber(_image);
                var modified = TakeNumber(_image);
                var data = new byte[(int)TakeNumber(_image)];
                for (var i = 0; i < data.Length; i++)
                    data[i] = _image[_at++];
                var node = Add(directory, new string(name), isDirectory, data, created, modified);
                if (isDirectory)
                    Take(node);
            }
        }

        private void Put(ulong value)
        {
            PutNumber(_image, _at, value);
            _at += 8;
        }

        private static void PutNumber(byte[] into, int at, ulong value)
        {
            for (var i = 0; i < 8; i++)
                into[at + i] = (byte)(value >> 8 * i);
        }

        private ulong TakeNumber(byte[] from)
        {
            ulong value = 0;
            for (var i = 7; i >= 0; i--)
                value = value << 8 | from[_at + i];
            _at += 8;
            return value;
        }

        // The first `length` bytes, in whole blocks.
        private Status Move(ulong block, byte[] bytes, int length, bool isWrite)
        {
            for (var at = 0; at < length;)
            {
                var room = (int)(MostBlocks * _blockBytes);
                var count = bytes.Length - at < room ? bytes.Length - at : room;
                var pages = PageBuffer.Allocate((count + PageBuffer.PageBytes - 1) / PageBuffer.PageBytes, out var status);
                if (pages == null)
                    return status;
                if (isWrite)
                    pages.Write(0, new ReadOnlySpan<byte>(bytes).Slice(at, count));
                var memory = pages.Detach();
                var blocks = (uint)count / _blockBytes;
                status = isWrite ? _volume.Write(block, blocks, memory, out var back) : _volume.Read(block, blocks, memory, out back);
                // It never left when nobody took it.
                memory = back.IsValid ? back : memory;
                if (status == Status.Ok && !isWrite)
                {
                    pages = PageBuffer.Open(memory, out status);
                    status = pages == null ? status : pages.Read(0, new Span<byte>(bytes).Slice(at, count));
                    if (pages != null)
                        memory = pages.Detach();
                }

                memory.Close();
                if (status != Status.Ok)
                    return status;
                at += count;
                block += blocks;
            }

            return Status.Ok;
        }
    }
}
