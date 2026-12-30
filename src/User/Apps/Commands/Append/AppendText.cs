#nullable enable
using DotOS.Abi;
using DotOS.Interfaces;

namespace DotOS.ShellCommands
{
    /// <summary><c>append &lt;file&gt; &lt;text&gt;</c>: a line at its end. The file is made when it is missing.</summary>
    internal static class AppendText
    {
        public static bool Run(CommandFiles files)
        {
            var text = files.Text;
            var bytes = new byte[text.Length + 1];
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] > '~')
                {
                    files.WriteLine("only ASCII text can be appended");
                    return false;
                }

                bytes[i] = (byte)text[i];
            }

            bytes[text.Length] = (byte)'\n';
            var status = files.Names.OpenFile(CommandFiles.First, FileRights.Write, FileCreation.IfMissing, out var file);
            if (status == Status.Ok)
            {
                status = file.Append(bytes);
                file.Close();
            }

            return files.Finish("appended to ", status);
        }
    }
}
