#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Interfaces;

namespace DotKernel.FileSystemSubsystem
{
    /// <summary>Paths as <see cref="IFileSystem"/> allows them (#75), as the names in them. Everything here comes from a client or a disk.</summary>
    internal static class FilePath
    {
        /// <summary>The names in <paramref name="path"/>, without empty ones and <c>.</c>; null when it is not one, as with any <c>..</c>.</summary>
        public static string[]? Split(string path)
        {
            if (path.Length > IFileSystem.MaxPathLength)
                return null;
            var names = new List<string>();
            var start = 0;
            for (var i = 0; i <= path.Length; i++)
            {
                if (i < path.Length && path[i] != '/')
                    continue;
                var name = path.Substring(start, i - start);
                start = i + 1;
                if (name.Length == 0 || name == ".")
                    continue;
                if (!IsName(name))
                    return null;
                names.Add(name);
            }

            return names.ToArray();
        }

        public static bool IsName(string name)
        {
            if (name.Length == 0 || name.Length > IFileSystemDriver.MaxNameLength || name == "." || name == "..")
                return false;
            foreach (var c in name.AsSpan())
            {
                if (c < ' ' || (c >= 0x7F && c < 0xA0) || c == '/')
                    return false;
            }

            return true;
        }

        public static string Join(string[] names) => names.Length == 0 ? "/" : "/" + string.Join("/", names);

        public static string[] Combine(string[] first, string[] second)
        {
            var all = new string[first.Length + second.Length];
            for (var i = 0; i < all.Length; i++)
                all[i] = i < first.Length ? first[i] : second[i - first.Length];
            return all;
        }

        public static string[] Skip(string[] names, int count)
        {
            var rest = new string[names.Length - count];
            for (var i = 0; i < rest.Length; i++)
                rest[i] = names[count + i];
            return rest;
        }

        /// <summary>
        /// Whether both could be the same name on a volume that ignores case: a mount point has to be found, and hides what is below it,
        /// however it is spelled there. Mount points are ASCII.
        /// </summary>
        public static bool AreAlike(string a, string b)
        {
            if (a.Length != b.Length)
                return false;
            for (var i = 0; i < a.Length; i++)
            {
                if (Lower(a[i]) != Lower(b[i]))
                    return false;
            }

            return true;
        }

        private static char Lower(char c) => c >= 'A' && c <= 'Z' ? (char)(c + 32) : c;
    }
}
