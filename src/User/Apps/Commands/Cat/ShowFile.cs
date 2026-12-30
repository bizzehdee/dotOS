#nullable enable
using System.Text;
using DotOS.Abi;
using DotOS.Interfaces;

namespace DotOS.ShellCommands
{
    /// <summary><c>cat &lt;file&gt;</c>: as text. Nothing in a file may do anything to the terminal.</summary>
    internal static class ShowFile
    {
        // A longer line of a file is shown as several.
        private const int LineCharacters = 200;

        public static bool Run(CommandFiles files)
        {
            var status = files.Names.OpenFile(CommandFiles.First, FileRights.Read, FileCreation.Never, out var file);
            if (status != Status.Ok)
                return files.Fail(files.Path, status);
            var bytes = new byte[4096];
            var line = new StringBuilder();
            int read;
            while ((status = file.Read(bytes, out read)) == Status.Ok && read != 0)
            {
                for (var i = 0; i < read; i++)
                {
                    var c = (char)bytes[i];
                    if (c != '\n' && c != '\r')
                        line.Append(c is '\t' or (>= ' ' and <= '~') ? c : '?');
                    if (c != '\n' && line.Length < LineCharacters)
                        continue;
                    files.WriteLine(line.ToString());
                    line.Clear();
                }
            }

            file.Close();
            if (line.Length != 0)
                files.WriteLine(line.ToString());
            return status == Status.Ok || files.Fail(files.Path, status);
        }
    }
}
