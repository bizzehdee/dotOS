using System;
using System.Threading;
using DotKernel.Abi;
using DotKernel.Core.Rt;
using DotKernel.User.Runtime;

namespace DotKernel.Hardware
{
    /// <summary>
    /// Physically contiguous memory a device reads and writes (#53, kernel DmaAlloc #54), mapped into this process. Its
    /// addresses are never given back to the page heap: a <see cref="Span"/> that outlives <see cref="Close"/> faults
    /// instead of reaching memory mapped there later (PLAN §21, 2026-12-21).
    /// </summary>
    public sealed unsafe class DmaMemory
    {
        private const Rights ReadWrite = Rights.Read | Rights.Write;

        private readonly ulong _address;
        private long _handle;              // 0 once closed; long for Interlocked

        private DmaMemory(ulong handle, ulong address, int length, ulong physical)
        {
            _handle = (long)handle;
            _address = address;
            Length = length;
            PhysicalAddress = physical;
        }

        public int Length { get; }

        /// <summary>Where the device finds it.</summary>
        public ulong PhysicalAddress { get; }

        /// <summary>
        /// <paramref name="length"/> bytes, zeroed, counted against <paramref name="grant"/> (or made through the hardware
        /// root), below 4 GiB when <paramref name="below4GiB"/>. Null, with the reason, when refused.
        /// </summary>
        public static DmaMemory Allocate(ulong grantOrRoot, int length, bool below4GiB, out Status status)
        {
            if (length <= 0)
            {
                status = Status.InvalidArgument;
                return null;
            }

            var pages = ((ulong)length + PageHeap.PageBytes - 1) / PageHeap.PageBytes;
            var info = default(DmaInfo);
            status = Syscalls.DmaAlloc(grantOrRoot, pages, below4GiB ? DmaFlags.Below4GiB : 0, &info);
            if (status != Status.Ok)
                return null;
            var address = PageHeap.Reserve(pages);
            status = address == 0 ? Status.QuotaExceeded : Syscalls.MemMap(info.Handle, address, ReadWrite);
            if (status != Status.Ok)
            {
                if (address != 0)
                    PageHeap.Unreserve(address, pages);  // nothing was mapped there
                Syscalls.CapClose(info.Handle);
                return null;
            }

            return new DmaMemory(info.Handle, address, length, info.Physical);
        }

        /// <summary>The memory, for the CPU to read and write.</summary>
        public Span<byte> Span
        {
            get
            {
                if (Volatile.Read(ref _handle) == 0)
                    RuntimeFailure.Now("DMA memory used after it was closed");
                return new Span<byte>((void*)_address, Length);
            }
        }

        /// <summary>Cache maintenance before a device reads [offset, offset + length) (toDevice) or after it wrote it.</summary>
        public Status Sync(int offset, int length, bool toDevice)
        {
            if (offset < 0 || length < 0 || offset > Length || length > Length - offset)
                return Status.InvalidArgument;
            var handle = Volatile.Read(ref _handle);
            if (handle == 0)
                return Status.InvalidHandle;
            return Syscalls.DmaSync((ulong)handle, (ulong)offset, (ulong)length, toDevice ? DmaDirection.ToDevice : DmaDirection.FromDevice);
        }

        /// <summary>Frees the memory; its addresses stay reserved.</summary>
        public void Close()
        {
            var handle = Interlocked.Exchange(ref _handle, 0);
            if (handle != 0)
                Syscalls.CapClose((ulong)handle);
        }
    }
}
