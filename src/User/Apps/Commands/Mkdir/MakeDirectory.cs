#nullable enable

namespace DotOS.ShellCommands
{
    /// <summary><c>mkdir &lt;directory&gt;</c>.</summary>
    internal static class MakeDirectory
    {
        public static bool Run(CommandFiles files) => files.Finish("made ", files.Names.MakeDirectory(CommandFiles.First));
    }
}
