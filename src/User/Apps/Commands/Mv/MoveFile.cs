#nullable enable
using DotOS.Abi;
using DotOS.Subsystems;

namespace DotOS.ShellCommands
{
    /// <summary><c>mv &lt;file or directory&gt; &lt;new name&gt;</c>.</summary>
    internal static class MoveFile
    {
        public static bool Run(CommandFiles files)
        {
            var status = files.Names.Rename(CommandFiles.First, CommandFiles.Second);
            if (status != Status.InvalidArgument || FilePath.VolumeOf(files.Path) == FilePath.VolumeOf(files.To))
            {
                // The directory of the new name is what is missing.
                if (status == Status.NotFound && files.Names.Stat(CommandFiles.First, out _) == Status.Ok)
                    return files.Fail(files.To, status);
                return files.Finish("moved ", status);
            }

            // Between volumes.
            if (files.Names.Stat(CommandFiles.First, out var entry) == Status.Ok && entry.IsDirectory)
            {
                files.WriteLine(files.Path + " is a directory; only files are moved to another volume");
                return false;
            }

            if (!FileCopy.Run(files.Names, CommandFiles.First, CommandFiles.Second, files.Path, files.To, files.WriteLine))
                return false;
            status = files.Names.Remove(CommandFiles.First);
            if (status == Status.Ok)
                return files.Finish("moved ", status);
            files.Fail(files.Path, status);
            files.WriteLine(files.Names.Remove(CommandFiles.Second) == Status.Ok ? "it was not moved" : "it is in both places now");
            return false;
        }
    }
}
