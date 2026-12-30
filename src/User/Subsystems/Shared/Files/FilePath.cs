#nullable enable
using System.Text;

namespace DotOS.Subsystems
{
    /// <summary>Parts of a path that begins at <c>/</c>.</summary>
    internal static class FilePath
    {
        /// <summary>Its last name; empty for <c>/</c>.</summary>
        public static string NameIn(string path)
        {
            var end = End(path);
            var start = Start(path, end);
            return path.Substring(start, end - start);
        }

        /// <summary>The directory that has it, without a <c>/</c> at the end unless it is that.</summary>
        public static string DirectoryOf(string path)
        {
            var end = End(path.Substring(0, Start(path, End(path))));
            return end == 0 ? "/" : path.Substring(0, end);
        }

        public static string Join(string directory, string name) => (directory.Length != 0 && directory[directory.Length - 1] == '/' ? directory : directory + "/") + name;

        /// <summary>Which volume it is on: the name after <c>/Volumes</c> in small letters, or none for the system's.</summary>
        public static string VolumeOf(string path)
        {
            var at = 0;
            return NextName(path, ref at) == "volumes" ? NextName(path, ref at) : string.Empty;
        }

        private static int End(string path)
        {
            var end = path.Length;
            while (end > 0 && path[end - 1] == '/')
                end--;
            return end;
        }

        private static int Start(string path, int end)
        {
            while (end > 0 && path[end - 1] != '/')
                end--;
            return end;
        }

        private static string NextName(string path, ref int at)
        {
            while (at < path.Length)
            {
                var name = new StringBuilder();
                for (; at < path.Length && path[at] != '/'; at++)
                    name.Append(path[at] is >= 'A' and <= 'Z' ? (char)(path[at] + ('a' - 'A')) : path[at]);
                at++;
                var text = name.ToString();
                if (text.Length != 0 && text != ".")
                    return text;
            }

            return string.Empty;
        }
    }
}
