#nullable enable
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Subsystems;

namespace DotOS.PackageSubsystem
{
    /// <summary>Whole directories of what is installed. Pure: tested on the host.</summary>
    internal static class FileTree
    {
        /// <summary>Removes what is at <paramref name="path"/> with all that is in it; what is not there is removed already.</summary>
        public static Status Remove(OpenedDirectory from, string path)
        {
            var status = NumberedNames.In(from, path, out var names);
            if (status == Status.NotFound)
                return Status.Ok;
            foreach (var name in names)
            {
                var removed = path.Length + 1 + name.Length > IFileSystem.MaxPathLength ? Status.InvalidArgument : Remove(from, path + "/" + name);
                if (removed != Status.Ok)
                    return removed;
            }

            return status is Status.Ok or Status.WrongType ? from.Remove(path) : status;
        }
    }
}
