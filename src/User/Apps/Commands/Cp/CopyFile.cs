#nullable enable
using DotOS.Subsystems;

namespace DotOS.ShellCommands
{
    /// <summary><c>cp &lt;file&gt; &lt;new file&gt;</c>.</summary>
    internal static class CopyFile
    {
        public static bool Run(CommandFiles files)
        {
            if (!FileCopy.Run(files.Names, CommandFiles.First, CommandFiles.Second, files.Path, files.To, files.WriteLine))
                return false;
            files.WriteLine("copied " + files.Path + " to " + files.To);
            return true;
        }
    }
}
