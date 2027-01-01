using System;
using DotOS.Abi;
using DotKernel.Core.Boot;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Processes
{
    /// <summary>
    /// An archive of programs (#48): a ustar archive in a memory object, mapped read-only in the runtime's window. Init's
    /// is the initrd, which the kernel gives it as its first grant. <see cref="Start"/> loads a program from it into a
    /// new process (<see cref="ProgramLoader"/>).
    /// </summary>
    public sealed unsafe class ProgramArchive
    {
        private const ulong PageBytes = PageHeap.PageBytes;
        private const int TypeBits = 8;
        private const int PagesShift = 32;

        private readonly MemoryObject _memory;
        private byte* _bytes;
        private ulong _length;

        private ProgramArchive(MemoryObject memory, byte* bytes, ulong length)
        {
            _memory = memory;
            _bytes = bytes;
            _length = length;
        }

        /// <summary>
        /// Maps <paramref name="archive"/>, which needs only Read, and keeps it until <see cref="Close"/> or <see cref="Detach"/>. Null when it is not
        /// a memory object, or cannot be mapped; <paramref name="status"/> says why.
        /// </summary>
        public static ProgramArchive Open(MemoryObject archive, out Status status)
        {
            status = Syscalls.CapInfo(archive.Handle, out var info);
            if (status != Status.Ok)
                return null;
            var pages = info >> PagesShift;
            if ((ObjectType)(info & ((1UL << TypeBits) - 1)) != ObjectType.MemoryObject || pages == 0)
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

            status = Syscalls.MemMap(archive.Handle, address, Rights.Read);
            if (status != Status.Ok)
            {
                PageHeap.Unreserve(address, pages);
                return null;
            }

            return new ProgramArchive(archive, (byte*)address, pages * PageBytes);
        }

        /// <summary>
        /// Unmaps it and gives the memory object back, to pass on (#78). Nothing is in the archive any more; not while another thread uses it.
        /// </summary>
        public MemoryObject Detach()
        {
            var address = (ulong)_bytes;
            var length = _length;
            _bytes = null;
            _length = 0;
            // Its addresses are given back only once nothing is mapped there.
            if (address != 0 && Syscalls.MemUnmap(_memory.Handle) == Status.Ok)
                PageHeap.Unreserve(address, length / PageBytes);
            return address != 0 ? _memory : default;
        }

        /// <summary>As <see cref="Detach"/>, and closes the memory object.</summary>
        public void Close()
        {
            var memory = Detach();
            if (memory.IsValid)
                memory.Close();
        }

        /// <summary>Its size, in whole pages.</summary>
        public ulong Bytes => _length;

        /// <summary>
        /// A copy of the whole archive in a new memory object of this process's, unmapped, so it can be moved to another
        /// process in a message (#49: Init hands ApiNative its programs this way). Invalid when the memory cannot be had;
        /// <paramref name="status"/> says why.
        /// </summary>
        public MemoryObject CopyArchive(out Status status) => Copy(null, out status);

        /// <summary>As <see cref="CopyArchive"/>, but only the members whose names <paramref name="isWanted"/> says yes to (#222).</summary>
        public MemoryObject CopyMembers(Func<string, bool> isWanted, out Status status) => Copy(isWanted, out status);

        /// <summary>How large the archive of <see cref="CopyMembers"/> is, in whole pages.</summary>
        public ulong BytesOf(Func<string, bool> isWanted) => (ArchiveSelection.Copy(_bytes, _length, isWanted, null) + PageBytes - 1) / PageBytes * PageBytes;

        // Every member when `isWanted` is null.
        private MemoryObject Copy(Func<string, bool> isWanted, out Status status)
        {
            var bytes = isWanted == null ? _length : ArchiveSelection.Copy(_bytes, _length, isWanted, null);
            var pages = (bytes + PageBytes - 1) / PageBytes;
            status = Syscalls.MemCreate(pages, out var handle);
            if (status != Status.Ok)
                return default;
            var address = PageHeap.Reserve(pages);
            if (address == 0)
            {
                Syscalls.CapClose(handle);
                status = Status.QuotaExceeded;
                return default;
            }

            status = Syscalls.MemMap(handle, address, Rights.Read | Rights.Write);
            if (status == Status.Ok)
            {
                var target = (byte*)address;
                if (isWanted != null)
                    ArchiveSelection.Copy(_bytes, _length, isWanted, target);
                for (ulong i = 0; isWanted == null && i < _length; i++)
                    target[i] = _bytes[i];
                Syscalls.MemUnmap(handle);
            }

            PageHeap.Unreserve(address, pages);
            if (status != Status.Ok)
            {
                Syscalls.CapClose(handle);
                return default;
            }

            return new MemoryObject(handle);
        }

        /// <summary>Whether the archive holds a program called <paramref name="name"/>.</summary>
        public bool Contains(string name) => TarArchive.TryFind(_bytes, _length, name, out _, out _);

        /// <summary>The names of the archive's members that start with <paramref name="prefix"/>, in archive order (#51).</summary>
        public string[] Names(string prefix)
        {
            var count = 0;
            ulong offset = 0;
            while (TarArchive.TryNext(_bytes, _length, ref offset, out var name, out _, out _))
            {
                if (name.StartsWith(prefix))
                    count++;
            }

            var names = new string[count];
            count = 0;
            offset = 0;
            while (TarArchive.TryNext(_bytes, _length, ref offset, out var name, out _, out _))
            {
                if (name.StartsWith(prefix))
                    names[count++] = name;
            }

            return names;
        }

        /// <summary>A copy of the member <paramref name="name"/>; null when absent or larger than <paramref name="maxBytes"/>.</summary>
        public byte[] Read(string name, int maxBytes)
        {
            if (!TarArchive.TryFind(_bytes, _length, name, out var data, out var size) || size > (ulong)maxBytes)
                return null;
            var copy = new byte[(int)size];
            for (var i = 0; i < copy.Length; i++)
                copy[i] = data[i];
            return copy;
        }

        /// <summary>
        /// Starts the program called <paramref name="name"/> in a new process, as <paramref name="options"/> say. On failure
        /// <paramref name="child"/> is null, everything made for it is gone, and <paramref name="reason"/> says what failed.
        /// </summary>
        public Status Start(string name, ProgramOptions options, out ChildProcess child, out string reason)
        {
            child = null;
            options ??= new ProgramOptions();
            if (!TarArchive.TryFind(_bytes, _length, name, out var file, out var size))
            {
                reason = "not in the archive";
                return Status.NotFound;
            }

            return ProgramLoader.Load(name, file, size, options, out child, out reason);
        }
    }
}
