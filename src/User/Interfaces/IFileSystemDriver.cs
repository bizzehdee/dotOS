using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Interfaces
{
    /// <summary>
    /// One volume's filesystem (#75, plan §8.1, §11): what a filesystem driver publishes for each volume it takes. It knows files and
    /// directories as numbered nodes and finds them by one name at a time; paths, mounts, access and who has what open are the FileSystem
    /// subsystem's, the only one with a session.
    /// <para>
    /// A node that <see cref="Lookup"/> or <see cref="Create"/> gives is held once more, until <see cref="Release"/>. While it is held its
    /// number means nothing else, and every way to the same file gives the same number. A file or directory that is removed while it is
    /// held goes from its directory at once and from the volume with its last release.
    /// </para>
    /// <para>
    /// A name has 1 to <see cref="MaxNameLength"/> UTF-16 units, none of them a control character or <c>/</c>, and is not <c>.</c> or
    /// <c>..</c>; the driver refuses others that its format cannot hold with <see cref="Status.InvalidArgument"/>. A node of the wrong
    /// kind, a file where a directory is meant or the other way round, gives <see cref="Status.WrongType"/>; a change to a volume that is
    /// read-only <see cref="Status.MissingRights"/>; and one that does not fit <see cref="Status.NoSpace"/>. Times are nanoseconds since
    /// 1970 in UTC, 0 when unknown.
    /// </para>
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IFileSystemDriver
    {
        public const ushort Protocol = 0x0016;

        /// <summary>The volume's top directory, which is always held.</summary>
        public const ulong RootNode = 1;

        public const int MaxNameLength = 255;

        /// <summary>As the offset of a <see cref="Write"/>: the file's end, wherever that is by then.</summary>
        public const ulong AtEnd = ulong.MaxValue;

        /// <summary>The highest position <see cref="ReadDirectory"/> may give.</summary>
        public const ulong LastPosition = (1UL << 63) - 1;

        /// <summary>
        /// The format (<c>fat32</c>), the volume's own label, its size and what is free in bytes, the most bytes one request may move, and
        /// whether it refuses changes.
        /// </summary>
        [IpcMethod(1)]
        Status Describe(out string format, out string label, out ulong totalBytes, out ulong freeBytes, out uint maxBytes, out bool isReadOnly);

        /// <summary>What <paramref name="name"/> in the directory is; with an empty name, <paramref name="directory"/> itself, of either kind.</summary>
        [IpcMethod(2)]
        Status Lookup(ulong directory, string name, out ulong node);

        /// <summary>An empty file or directory; <see cref="Status.AlreadyExists"/> when the name is taken.</summary>
        [IpcMethod(3)]
        Status Create(ulong directory, string name, bool isDirectory, ulong time, out ulong node);

        [IpcMethod(4)]
        Status Release(ulong node);

        [IpcMethod(5)]
        Status GetAttributes(ulong node, out bool isDirectory, out ulong length, out ulong created, out ulong modified);

        /// <summary>
        /// Fills the start of <paramref name="buffer"/> with up to <paramref name="count"/> bytes from <paramref name="offset"/>;
        /// <paramref name="read"/> is less only where the file ends, and 0 from there on. The buffer moves as with
        /// <see cref="IBlockDevice"/>: it comes back whatever the outcome.
        /// </summary>
        [IpcMethod(6)]
        Status Read(ulong node, ulong offset, uint count, MemoryObject buffer, out MemoryObject filled, out uint read);

        /// <summary>
        /// Writes the start of <paramref name="buffer"/> at <paramref name="offset"/> or <see cref="AtEnd"/>, which makes the file longer
        /// where it has to; what it then skips reads as zeros. <paramref name="writtenAt"/> is where it went. After anything but Ok part
        /// of it may have been written.
        /// </summary>
        [IpcMethod(7)]
        Status Write(ulong node, ulong offset, uint count, MemoryObject buffer, ulong time, out MemoryObject returned, out ulong writtenAt);

        /// <summary>Cuts the file off, or adds zeros to it.</summary>
        [IpcMethod(8)]
        Status SetLength(ulong node, ulong length, ulong time);

        /// <summary>
        /// The entry at <paramref name="position"/> (0 to begin) and where the next one is, at most <see cref="LastPosition"/>;
        /// <see cref="Status.NotFound"/> past the last. What stays in the directory during a walk is given once, whatever else comes and
        /// goes. Neither <c>.</c> nor <c>..</c> is given.
        /// </summary>
        [IpcMethod(9)]
        Status ReadDirectory(ulong node, ulong position, out ulong next, out string name, out bool isDirectory, out ulong length, out ulong modified);

        /// <summary>Removes a file or an empty directory; <see cref="Status.NotEmpty"/> for another.</summary>
        [IpcMethod(10)]
        Status Remove(ulong directory, string name);

        /// <summary>
        /// Moves or renames; also to another spelling of the same name. <see cref="Status.AlreadyExists"/> when something else has the new
        /// name, <see cref="Status.InvalidArgument"/> for a directory that would end up in itself.
        /// </summary>
        [IpcMethod(11)]
        Status Rename(ulong directory, string name, ulong newDirectory, string newName);

        /// <summary>Every change that had succeeded before this call would outlive a loss of power once it returns Ok.</summary>
        [IpcMethod(12)]
        Status Flush();

        /// <summary>
        /// Two directories within one change places (#166): each name then has what the other had. A loss of power leaves both as they were or both changed;
        /// <see cref="Status.NotImplemented"/> where that cannot be promised, <see cref="Status.WrongType"/> for a file.
        /// </summary>
        [IpcMethod(13)]
        Status Exchange(ulong directory, string name, string otherName);
    }
}
