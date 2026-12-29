using System.Runtime.CompilerServices;
using System.Threading;
using DotKernel.Abi;
using DotKernel.Core.Rt;
using DotKernel.User.Runtime;

namespace DotKernel.Hardware
{
    /// <summary>
    /// An <see cref="MmioRegion"/> mapped into this process (#53): volatile 8, 16, 32 and 64-bit register accesses, each
    /// checked against the window and aligned to its width. A wrong offset is a driver's bug and ends the process. The
    /// addresses are never given back to the page heap, so an access racing <see cref="Close"/> faults instead of reaching
    /// whatever would be mapped there next. Closing gives up the capability, which unmaps the window (#54).
    /// </summary>
    public sealed unsafe class RegisterWindow
    {
        private readonly ulong _address;
        private long _handle;              // 0 once closed; long for Interlocked

        private readonly bool _isWriteCombining;

        private RegisterWindow(ulong handle, ulong address, ulong bytes, bool isWriteCombining)
        {
            _isWriteCombining = isWriteCombining;
            _handle = (long)handle;
            _address = address;
            Length = bytes;
        }

        /// <summary>Its size in bytes.</summary>
        public ulong Length { get; }

        /// <summary>
        /// Maps <paramref name="region"/>, uncached, or write-combining when <paramref name="writeCombining"/>; the window
        /// owns the capability from then on. Null, with the reason, when the kernel or the address space refuses.
        /// </summary>
        public static RegisterWindow Map(MmioRegion region, bool writeCombining, out Status status)
        {
            var pages = region.Pages;
            if (pages == 0)
            {
                status = Status.WrongType;
                return null;
            }

            var address = PageHeap.Reserve(pages);
            if (address == 0)
            {
                status = Status.QuotaExceeded;
                return null;
            }

            status = Syscalls.MmioMap(region.Handle, address, writeCombining ? MmioMapFlags.WriteCombining : 0);
            if (status != Status.Ok)
            {
                PageHeap.Unreserve(address, pages);      // nothing was mapped there
                return null;
            }

            return new RegisterWindow(region.Handle, address, pages * PageHeap.PageBytes, writeCombining);
        }

        /// <summary>Whether the capability it was mapped through is gone: closed, revoked or never there.</summary>
        public bool IsGone
        {
            get
            {
                var handle = Volatile.Read(ref _handle);
                return handle == 0 || Syscalls.CapInfo((ulong)handle, out _) != Status.Ok;
            }
        }

        // The reads are never inlined (#148): a caller that uses only a value's low byte would let the JIT read only that byte,
        // volatile or not, and many devices answer only accesses of a register's full width. A call returns the whole value.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public byte Read8(ulong offset) => Volatile.Read(ref *(byte*)At(offset, 1));

        [MethodImpl(MethodImplOptions.NoInlining)]
        public ushort Read16(ulong offset) => Volatile.Read(ref *(ushort*)At(offset, 2));

        [MethodImpl(MethodImplOptions.NoInlining)]
        public uint Read32(ulong offset) => Volatile.Read(ref *(uint*)At(offset, 4));

        [MethodImpl(MethodImplOptions.NoInlining)]
        public ulong Read64(ulong offset) => Volatile.Read(ref *(ulong*)At(offset, 8));

        public void Write8(ulong offset, byte value) => Volatile.Write(ref *(byte*)At(offset, 1), value);

        public void Write16(ulong offset, ushort value) => Volatile.Write(ref *(ushort*)At(offset, 2), value);

        public void Write32(ulong offset, uint value) => Volatile.Write(ref *(uint*)At(offset, 4), value);

        public void Write64(ulong offset, ulong value) => Volatile.Write(ref *(ulong*)At(offset, 8), value);

        /// <summary>
        /// Many at once (#94), in no order and of no particular width, so only for write-combining memory: a framebuffer's pixels.
        /// </summary>
        public void Write(ulong offset, System.ReadOnlySpan<uint> values)
        {
            var to = (uint*)Range(offset, (ulong)values.Length * sizeof(uint), sizeof(uint));
            for (var i = 0; i < values.Length; i++)
                to[i] = values[i];
        }

        /// <summary>The same, byte by byte.</summary>
        public void Write(ulong offset, System.ReadOnlySpan<byte> values)
        {
            var to = (byte*)Range(offset, (ulong)values.Length, 1);
            for (var i = 0; i < values.Length; i++)
                to[i] = values[i];
        }

        /// <summary>Gives up the capability, which unmaps the window; its addresses stay reserved.</summary>
        public void Close()
        {
            var handle = Interlocked.Exchange(ref _handle, 0);
            if (handle != 0)
                Syscalls.CapClose((ulong)handle);
        }

        private ulong Range(ulong offset, ulong bytes, ulong width)
        {
            if (!_isWriteCombining)
                RuntimeFailure.Now("many registers written at once");
            if (offset > Length || bytes > Length - offset || offset % width != 0)
                RuntimeFailure.Now("a write outside its window, or not aligned to its width");
            if (Volatile.Read(ref _handle) == 0)
                RuntimeFailure.Now("a write after its window was closed");
            return _address + offset;
        }

        private ulong At(ulong offset, ulong width)
        {
            if (offset >= Length || width > Length - offset || offset % width != 0)
                RuntimeFailure.Now("a register access outside its window, or not aligned to its width");
            if (Volatile.Read(ref _handle) == 0)
                RuntimeFailure.Now("a register access after its window was closed");
            return _address + offset;
        }
    }
}
