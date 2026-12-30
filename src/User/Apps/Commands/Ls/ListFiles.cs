#nullable enable
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Subsystems;

namespace DotOS.ShellCommands
{
    /// <summary><c>ls [directory]</c>: what is in it, or the file itself. Tested on the host, as all the commands.</summary>
    internal static class ListFiles
    {
        private const int SizeWidth = 12;

        public static bool Run(CommandFiles files)
        {
            var status = files.Names.Stat(CommandFiles.First, out var found);
            if (status != Status.Ok)
                return files.Fail(files.Path, status);
            if (!found.IsDirectory)
            {
                ShowEntry(files, found, FilePath.NameIn(files.Path));
                return true;
            }

            status = files.Names.OpenDirectory(CommandFiles.First, FileRights.List, out var directory);
            if (status != Status.Ok)
                return files.Fail(files.Path, status);
            ulong position = 0;
            while ((status = directory.Next(ref position, out var entry)) == Status.Ok)
                ShowEntry(files, entry, entry.Name);
            directory.Close();
            return status == Status.NotFound || files.Fail(files.Path, status);
        }

        private static void ShowEntry(CommandFiles files, FileEntry entry, string name)
        {
            var time = entry.Modified == 0 ? "-" : UtcText.Format(entry.Modified);
            var size = entry.IsDirectory ? "-" : entry.Length.ToString();
            files.WriteLine(Pad(time.Length, UtcText.Length) + time + Pad(size.Length, SizeWidth) + size + "  " + name + (entry.IsDirectory ? "/" : string.Empty));
        }

        private static string Pad(int length, int width) => length < width ? new string(' ', width - length) : string.Empty;
    }
}
