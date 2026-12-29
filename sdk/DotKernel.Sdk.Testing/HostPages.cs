using System;
using System.Collections.Generic;
using DotKernel.Abi;

namespace DotKernel.Ipc
{
    /// <summary>
    /// The runtime's <c>PageBuffer</c>, on the host (#70): the same contract over ordinary memory. A memory object is a number here,
    /// which means the same to a test and to the server it calls, and is gone once closed.
    /// </summary>
    public sealed class PageBuffer
    {
        public const int PageBytes = 4096;

        private static readonly object s_lock = new();
        private static readonly Dictionary<ulong, (byte[] Bytes, bool IsMapped)> s_objects = new();
        private static ulong s_next = 0x9000_0000;

        private readonly object _lock = new();
        private readonly byte[] _bytes;
        private MemoryObject _memory;

        private PageBuffer(MemoryObject memory, byte[] bytes)
        {
            _memory = memory;
            _bytes = bytes;
        }

        /// <summary>Memory objects made and not closed, for a test that none is lost.</summary>
        public static int Live
        {
            get
            {
                lock (s_lock)
                    return s_objects.Count;
            }
        }

        public int Length => _bytes.Length;

        public static PageBuffer Allocate(int pages, out Status status)
        {
            status = pages <= 0 ? Status.InvalidArgument : Status.Ok;
            if (status != Status.Ok)
                return null;
            MemoryObject memory;
            lock (s_lock)
            {
                memory = new MemoryObject(++s_next);
                s_objects[memory.Handle] = (new byte[pages * PageBytes], false);
            }

            return Open(memory, out status);
        }

        public static PageBuffer Open(MemoryObject memory, out Status status)
        {
            lock (s_lock)
            {
                var exists = s_objects.TryGetValue(memory.Handle, out var found);
                status = !exists ? Status.InvalidHandle : found.IsMapped ? Status.InvalidArgument : Status.Ok;
                if (status != Status.Ok)
                    return null;
                s_objects[memory.Handle] = (found.Bytes, true);
                return new PageBuffer(memory, found.Bytes);
            }
        }

        public Status Write(int offset, ReadOnlySpan<byte> source)
        {
            lock (_lock)
            {
                var status = Check(offset, source.Length);
                if (status == Status.Ok)
                    source.CopyTo(_bytes.AsSpan(offset));
                return status;
            }
        }

        public Status Write(int offset, ReadOnlySpan<uint> source) =>
            offset % sizeof(uint) != 0 ? Status.InvalidArgument : Write(offset, System.Runtime.InteropServices.MemoryMarshal.AsBytes(source));

        public Status Read(int offset, Span<uint> destination) =>
            offset % sizeof(uint) != 0 ? Status.InvalidArgument : Read(offset, System.Runtime.InteropServices.MemoryMarshal.AsBytes(destination));

        public Status Read(int offset, Span<byte> destination)
        {
            lock (_lock)
            {
                var status = Check(offset, destination.Length);
                if (status == Status.Ok)
                    _bytes.AsSpan(offset, destination.Length).CopyTo(destination);
                return status;
            }
        }

        public MemoryObject Detach()
        {
            lock (_lock)
            {
                var memory = _memory;
                _memory = default;
                lock (s_lock)
                {
                    if (memory.IsValid && s_objects.ContainsKey(memory.Handle))
                        s_objects[memory.Handle] = (_bytes, false);
                }

                return memory;
            }
        }

        public void Close() => Detach().Close();

        internal static Status Free(MemoryObject memory)
        {
            lock (s_lock)
                return s_objects.Remove(memory.Handle) ? Status.Ok : Status.InvalidHandle;
        }

        private Status Check(int offset, int length) => !_memory.IsValid ? Status.InvalidHandle
            : offset < 0 || offset > Length || length > Length - offset ? Status.InvalidArgument : Status.Ok;
    }

    public readonly partial struct MemoryObject
    {
        /// <summary>Frees the memory, on the host.</summary>
        public Status Close() => PageBuffer.Free(this);
    }
}
