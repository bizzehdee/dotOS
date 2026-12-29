using System;
using DotKernel.Abi;
using DotKernel.Core.Rt;
using DotKernel.User.Runtime;

namespace DotKernel.Ipc
{
    /// <summary>
    /// Memory made to be sent (#70, plan §8.0): a memory object, mapped here, whose bytes are copied in and out. It gives no
    /// <c>Span</c>: one kept past <see cref="Detach"/> would reach whatever is mapped at those addresses next. Thread-safe. The
    /// host tests have their own in DotKernel.Sdk.Testing.
    /// </summary>
    public sealed unsafe class PageBuffer
    {
        public const int PageBytes = 4096;

        private const ulong TypeMask = 0xFF;
        private const int PagesShift = 32;

        private MemoryObject _memory;
        private ulong _address;                 // 0 once detached
        private Lock _lock;

        private PageBuffer(MemoryObject memory, ulong address, int length)
        {
            _memory = memory;
            _address = address;
            Length = length;
        }

        /// <summary>Its size in bytes, a whole number of pages.</summary>
        public int Length { get; }

        /// <summary><paramref name="pages"/> zeroed pages of new memory, which this process pays for; null, with the reason, when refused.</summary>
        public static PageBuffer Allocate(int pages, out Status status)
        {
            ulong handle = 0;
            status = pages <= 0 ? Status.InvalidArgument : Syscalls.MemCreate((ulong)pages, out handle);
            if (status == Status.QuotaExceeded)
            {
                // What the heap no longer uses counts too (#160).
                Allocation.Collect();
                status = Syscalls.MemCreate((ulong)pages, out handle);
            }

            if (status != Status.Ok)
                return null;
            var memory = new MemoryObject(handle);
            var buffer = Open(memory, out status);
            if (buffer == null)
                memory.Close();
            return buffer;
        }

        /// <summary>
        /// Memory that arrived: this one's until <see cref="Detach"/>. Null, with the reason, when it is no memory object or cannot be
        /// mapped to read and write; then <paramref name="memory"/> is still the caller's.
        /// </summary>
        public static PageBuffer Open(MemoryObject memory, out Status status)
        {
            status = Syscalls.CapInfo(memory.Handle, out var info);
            var pages = info >> PagesShift;
            if (status == Status.Ok && ((info & TypeMask) != (ulong)ObjectType.MemoryObject || pages == 0 || pages > int.MaxValue / PageBytes))
                status = Status.WrongType;
            if (status != Status.Ok)
                return null;
            var address = PageHeap.Reserve(pages);
            status = address == 0 ? Status.QuotaExceeded : Syscalls.MemMap(memory.Handle, address, Rights.Read | Rights.Write);
            if (address != 0 && status == Status.QuotaExceeded)
            {
                Allocation.Collect();
                status = Syscalls.MemMap(memory.Handle, address, Rights.Read | Rights.Write);
            }

            if (status == Status.Ok)
                return new PageBuffer(memory, address, (int)pages * PageBytes);
            if (address != 0)
                PageHeap.Unreserve(address, pages);         // nothing was mapped there
            return null;
        }

        /// <summary>Copies <paramref name="source"/> in at <paramref name="offset"/>; <see cref="Status.InvalidArgument"/> when it does not fit.</summary>
        public Status Write(int offset, ReadOnlySpan<byte> source)
        {
            _lock.Enter();
            var status = Check(offset, source.Length);
            if (status == Status.Ok)
                source.CopyTo(new Span<byte>((byte*)_address + offset, source.Length));
            _lock.Exit();
            return status;
        }

        /// <summary>Fills <paramref name="destination"/> from <paramref name="offset"/>; <see cref="Status.InvalidArgument"/> past the end.</summary>
        public Status Read(int offset, Span<byte> destination)
        {
            _lock.Enter();
            var status = Check(offset, destination.Length);
            if (status == Status.Ok)
                new ReadOnlySpan<byte>((byte*)_address + offset, destination.Length).CopyTo(destination);
            _lock.Exit();
            return status;
        }

        /// <summary>The same for pixels and other words, the lowest byte first (#95); the offset is a multiple of 4.</summary>
        public Status Write(int offset, ReadOnlySpan<uint> source)
        {
            _lock.Enter();
            var status = CheckWords(offset, source.Length);
            if (status == Status.Ok)
                source.CopyTo(new Span<uint>((byte*)_address + offset, source.Length));
            _lock.Exit();
            return status;
        }

        public Status Read(int offset, Span<uint> destination)
        {
            _lock.Enter();
            var status = CheckWords(offset, destination.Length);
            if (status == Status.Ok)
                new ReadOnlySpan<uint>((byte*)_address + offset, destination.Length).CopyTo(destination);
            _lock.Exit();
            return status;
        }

        /// <summary>Unmaps it and gives the memory back, to be sent; the buffer is of no more use. An invalid one when it was detached already.</summary>
        public MemoryObject Detach()
        {
            _lock.Enter();
            var memory = _memory;
            var address = _address;
            _memory = default;
            _address = 0;
            // Its addresses are given back only once nothing is mapped there.
            if (address != 0 && Syscalls.MemUnmap(memory.Handle) == Status.Ok)
                PageHeap.Unreserve(address, (ulong)(Length / PageBytes));
            _lock.Exit();
            return memory;
        }

        public void Close()
        {
            var memory = Detach();
            if (memory.IsValid)
                memory.Close();
        }

        private Status CheckWords(int offset, int count) => offset % sizeof(uint) != 0 || count > Length / sizeof(uint) ? Status.InvalidArgument : Check(offset, count * sizeof(uint));

        private Status Check(int offset, int length) => _address == 0 ? Status.InvalidHandle
            : offset < 0 || offset > Length || length > Length - offset ? Status.InvalidArgument : Status.Ok;
    }
}
