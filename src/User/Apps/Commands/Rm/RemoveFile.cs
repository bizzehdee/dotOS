#nullable enable

namespace DotOS.ShellCommands
{
    /// <summary><c>rm &lt;file or empty directory&gt;</c>.</summary>
    internal static class RemoveFile
    {
        public static bool Run(CommandFiles files) => files.Finish("removed ", files.Names.Remove(CommandFiles.First));
    }
}
