using System;
using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Interfaces
{
    /// <summary>What a session to a file or directory allows (#75).</summary>
    [Flags]
    public enum FileRights : byte
    {
        None = 0,

        /// <summary>Read the file; look at the directory and open what is in it.</summary>
        Read = 1,

        /// <summary>Write the file; create, remove and rename in the directory.</summary>
        Write = 2,

        /// <summary>See what is in the directory, and open none of it (#228). <see cref="Read"/> has it too.</summary>
        List = 4,
    }

    /// <summary>What <see cref="IFileSystem.Open"/> does when there is no such file, or already one (#75).</summary>
    public enum FileCreation : byte
    {
        /// <summary>It must be there.</summary>
        Never = 0,

        /// <summary>It is made, and must not have been there.</summary>
        Always = 1,

        /// <summary>It is made if it is not there.</summary>
        IfMissing = 2,
    }

    /// <summary>
    /// The FileSystem subsystem (#75, plan §2, §5). Each capability to it is a session to one open file or directory, and is the only way to
    /// that file: whoever has it can use it and pass it on, and a directory's reaches what is in the directory and nothing else. An admin's
    /// (<see cref="ServiceRoles.Admin"/>) is the top directory <c>/</c>: the volume the system was started from (#77), with every other one
    /// in <c>/Volumes</c>. Without that volume there is only <c>/Volumes</c>. One with <see cref="ServiceRoles.FileReader"/> (#78) is <c>/</c> too,
    /// to read only, and one with <see cref="ServiceRoles.FileEditor"/> (#174) cannot change <c>/System</c>, <c>/Apps</c> and <c>/EFI</c>. Others are one directory: <c>/Data</c> with <see cref="ServiceRoles.AppData"/> (#74), and since #78 <c>/Apps</c> with
    /// <see cref="ServiceRoles.AppFiles"/>, <c>/System/Drivers</c> with <see cref="ServiceRoles.DriverFiles"/>, <c>/System/Logs</c> with <see cref="ServiceRoles.LogFiles"/> and <c>/System/Config</c> with
    /// <see cref="ServiceRoles.ConfigFiles"/>, <c>/Data/fetch</c> with <see cref="ServiceRoles.FetchedFiles"/> (#98), and
    /// <c>/Shared</c> with <see cref="ServiceRoles.SharedFiles"/> (#227), and <c>/EFI</c> with <see cref="ServiceRoles.Firmware"/> (#166).
    /// With <see cref="ServiceRoles.PickedFiles"/> (#186) it is <c>/</c> without the system's own directories and the apps'.
    /// <para>
    /// A path has up to <see cref="MaxPathLength"/> UTF-16 units, starts at the session's directory, with or without a <c>/</c> in front, and
    /// has names separated by <c>/</c>, as <see cref="IFileSystemDriver"/> allows them. An empty one is the directory itself. <c>..</c> is
    /// refused with <see cref="Status.InvalidArgument"/>, as is any other bad name.
    /// </para>
    /// <para>
    /// Any call can give <see cref="Status.WouldBlock"/> when others keep the volume busy: try again shortly, as <see cref="OpenedFile"/> and
    /// <see cref="OpenedDirectory"/> do. <see cref="Status.DeviceRemoved"/> says that the volume has gone, and <see cref="Status.PeerDied"/>
    /// that the session was closed or did not outlive its driver or FileSystem: open the file again. <see cref="Status.MissingRights"/>
    /// also comes from a volume that is read-only, <see cref="Status.WrongType"/> from a file where a directory is meant or the other way
    /// round. Times are nanoseconds since 1970 in UTC, 0 when unknown.
    /// </para>
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IFileSystem
    {
        public const ushort Protocol = 0x0017;

        public const int MaxPathLength = 256;

        /// <summary>As the offset of a <see cref="Write"/>: the file's end, wherever that is by then.</summary>
        public const ulong AtEnd = IFileSystemDriver.AtEnd;

        /// <summary>
        /// A session of its own to a file, or to a directory that is there, with <paramref name="rights"/>, at least one and none that this
        /// one lacks. Creating takes <see cref="FileRights.Write"/>. <see cref="Close"/> ends it; <see cref="Status.QuotaExceeded"/> when
        /// too many are open.
        /// </summary>
        [IpcMethod(1)]
        Status Open(string path, FileRights rights, FileCreation creation, out Endpoint session, out bool isDirectory);

        [IpcMethod(2)]
        Status MakeDirectory(string path);

        /// <summary>
        /// Removes a file or an empty directory. Those who have the file open can go on using it, and its room is free once they have
        /// closed it.
        /// </summary>
        [IpcMethod(3)]
        Status Remove(string path);

        /// <summary>
        /// Moves or renames within one volume (<see cref="Status.InvalidArgument"/> across two); it replaces nothing, but gives
        /// <see cref="Status.AlreadyExists"/>.
        /// </summary>
        [IpcMethod(4)]
        Status Rename(string path, string newPath);

        /// <summary>What <paramref name="path"/> is; of an open file with an empty path.</summary>
        [IpcMethod(5)]
        Status Stat(string path, out bool isDirectory, out ulong length, out ulong created, out ulong modified);

        /// <summary>
        /// The directory's entry at <paramref name="position"/> (0 to begin) and where the next one is; <see cref="Status.NotFound"/> past the
        /// last. What stays during a walk is given once, whatever else comes and goes.
        /// </summary>
        [IpcMethod(6)]
        Status ReadDirectory(ulong position, out ulong next, out string name, out bool isDirectory, out ulong length, out ulong modified);

        /// <summary>As <see cref="IFileSystemDriver.Read"/>, at most <see cref="MaxBytes"/> at once.</summary>
        [IpcMethod(7)]
        Status Read(ulong offset, uint count, MemoryObject buffer, out MemoryObject filled, out uint read);

        /// <summary>As <see cref="IFileSystemDriver.Write"/>, at most <see cref="MaxBytes"/> at once.</summary>
        [IpcMethod(8)]
        Status Write(ulong offset, uint count, MemoryObject buffer, out MemoryObject returned, out ulong writtenAt);

        [IpcMethod(9)]
        Status SetLength(ulong length);

        /// <summary>
        /// Every change on the file's volume that had succeeded before this call would outlive a loss of power once it returns Ok; of
        /// <c>/</c>, on every volume.
        /// </summary>
        [IpcMethod(10)]
        Status Flush();

        /// <summary>
        /// Ends the session and every one opened through it, whoever has them by now. An admin's stays, and ends all those opened through
        /// the same badge.
        /// </summary>
        [IpcMethod(11)]
        Status Close();

        /// <summary>
        /// Admin: the volume that was mounted first after <paramref name="after"/> (0 to begin), as with
        /// <see cref="IStorage.NextVolume"/>; <see cref="Status.NotFound"/> past the last.
        /// </summary>
        [IpcMethod(12)]
        Status NextVolume(ulong after, out ulong number, out string path, out string format, out string label, out ulong totalBytes, out ulong freeBytes, out bool isReadOnly);

        /// <summary>The most bytes a <see cref="Read"/> or <see cref="Write"/> of this session may move.</summary>
        [IpcMethod(13)]
        Status MaxBytes(out uint bytes);

        /// <summary>What the two names of <see cref="OpenNames"/> are called in its session.</summary>
        public const string FirstName = "1";

        public const string SecondName = "2";

        /// <summary>
        /// A session to one name or two and nothing else (#228), whether there is something by them or not: to give to a program that is to work on those alone. In it they are
        /// <see cref="FirstName"/> and <see cref="SecondName"/>, which the calls with a path take, each as far as its rights go. Nothing below them can be reached, and a directory
        /// that is opened through one only with <see cref="FileRights.List"/>. <see cref="Flush"/> is for the volumes that they are on. A bad path is refused when it is used.
        /// Only for a caller with a role: <see cref="Status.MissingRights"/> through a session, and for rights that the caller lacks.
        /// </summary>
        /// <param name="secondRights"><see cref="FileRights.None"/> when there is no second.</param>
        [IpcMethod(14)]
        Status OpenNames(string first, FileRights firstRights, string second, FileRights secondRights, out Endpoint session);

        /// <summary>The path that <paramref name="name"/> stands for in a session of <see cref="OpenNames"/>, as it was given; <see cref="Status.NotFound"/> when there is none.</summary>
        [IpcMethod(15)]
        Status NamedPath(string name, out string path);

        /// <summary>
        /// Two directories that are in the same one change places (#166), as <see cref="IFileSystemDriver.Exchange"/> has it. Whoever has something open there goes on with it.
        /// <see cref="Status.InvalidArgument"/> when they are in two. It is on the disk after a <see cref="Flush"/>.
        /// </summary>
        [IpcMethod(16)]
        Status Exchange(string path, string otherPath);
    }
}
