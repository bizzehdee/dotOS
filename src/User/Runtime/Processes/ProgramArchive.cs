using DotKernel.Abi;
using DotKernel.Core.Boot;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Processes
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

        private readonly byte* _bytes;
        private readonly ulong _length;

        private ProgramArchive(byte* bytes, ulong length)
        {
            _bytes = bytes;
            _length = length;
        }

        /// <summary>
        /// Maps <paramref name="archive"/>, which needs only Read, and keeps it for this process's life. Null when it is not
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

            return new ProgramArchive((byte*)address, pages * PageBytes);
        }

        /// <summary>Whether the archive holds a program called <paramref name="name"/>.</summary>
        public bool Contains(string name) => TarArchive.TryFind(_bytes, _length, name, out _, out _);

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
