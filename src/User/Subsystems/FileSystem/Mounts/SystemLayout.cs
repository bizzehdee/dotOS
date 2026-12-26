#nullable enable
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.FileSystemSubsystem
{
    /// <summary>The directories that the system volume always has (#77, plan §14.1).</summary>
    internal static class SystemLayout
    {
        /// <summary>Where each app has its own directory (#74).</summary>
        public const string Data = "Data";

        private static readonly string[] s_directories = { "System", "Apps", Data, "Home" };

        /// <summary>
        /// Makes those that are missing and flushes them; before the volume is mounted, so nobody finds it without them. What is there stays
        /// as it is. The first failure, after trying all: <see cref="Status.WrongType"/> for a file in the place of one.
        /// </summary>
        public static Status Make(MountedVolume volume, ulong time)
        {
            var first = Status.Ok;
            var isChanged = false;
            foreach (var name in s_directories)
            {
                var status = volume.Driver.Lookup(IFileSystemDriver.RootNode, name, out var node);
                var isMissing = status == Status.NotFound;
                if (isMissing)
                    status = volume.IsReadOnly ? Status.MissingRights : volume.Driver.Create(IFileSystemDriver.RootNode, name, true, time, out node);
                isChanged |= isMissing && status == Status.Ok;
                if (status == Status.Ok)
                {
                    status = volume.Driver.GetAttributes(node, out var isDirectory, out _, out _, out _);
                    if (status == Status.Ok && !isDirectory)
                        status = Status.WrongType;
                    volume.Release(node);
                }

                if (status == Status.Ok)
                    continue;
                Debug.Print("the system volume has no directory " + name + ": " + ((ulong)status).ToString());
                first = first == Status.Ok ? status : first;
            }

            var flushed = isChanged ? volume.Driver.Flush() : Status.Ok;
            return first == Status.Ok ? flushed : first;
        }
    }
}
