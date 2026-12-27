#nullable enable
namespace DotKernel.Subsystems
{
    /// <summary>
    /// Which names can be a file's or directory's without meaning another's (#74, #78). FAT ignores case and also finds a file by a short name such
    /// as <c>GREETE~1</c>. Pure: tested on the host.
    /// </summary>
    internal static class FileNames
    {
        public const int MaxLength = 64;

        /// <summary>Small letters, digits, <c>-</c>, <c>_</c> and <c>.</c>, the last not at an end.</summary>
        public static bool IsSafe(string name)
        {
            if (name.Length == 0 || name.Length > MaxLength || name[0] == '.' || name[name.Length - 1] == '.')
                return false;
            for (var i = 0; i < name.Length; i++)
            {
                var c = name[i];
                if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.'))
                    return false;
            }

            return true;
        }
    }
}
