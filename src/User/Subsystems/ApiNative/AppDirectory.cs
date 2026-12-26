#nullable enable
namespace DotKernel.ApiNative
{
    /// <summary>
    /// Which apps can have a directory in <c>/Data</c> by their name (#74). FAT ignores case and also finds a file by a short name such as
    /// <c>GREETE~1</c>, so a name is taken only if it can mean no other app's directory. Pure: tested on the host.
    /// </summary>
    internal static class AppDirectory
    {
        private const int MaxLength = 64;

        /// <summary>Small letters, digits, <c>-</c>, <c>_</c> and <c>.</c>, the last not at an end.</summary>
        public static bool IsName(string app)
        {
            if (app.Length == 0 || app.Length > MaxLength || app[0] == '.' || app[app.Length - 1] == '.')
                return false;
            for (var i = 0; i < app.Length; i++)
            {
                var c = app[i];
                if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.'))
                    return false;
            }

            return true;
        }
    }
}
