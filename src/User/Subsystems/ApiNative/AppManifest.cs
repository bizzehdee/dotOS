#nullable enable
namespace DotKernel.ApiNative
{
    /// <summary>When ApiNative restarts an app (#58).</summary>
    internal enum AppRestart
    {
        /// <summary>Never: a crash is reported, and the app stays down. The default.</summary>
        Never,

        /// <summary>After a crash, under the supervisors' policy; never after a clean exit.</summary>
        OnCrash,
    }

    /// <summary>
    /// An app's manifest (#58), the <c>&lt;program&gt;.manifest</c> beside it in the initrd: <c>key = value</c> lines, with
    /// <c>;</c> or <c>#</c> comments, in the drivers' form. Only <c>restart</c> (<c>never</c> or <c>on-crash</c>) so far;
    /// #59 adds what the app may hold. Anything else is refused, so a typo never passes as a default. Pure: tested on the host.
    /// </summary>
    internal sealed class AppManifest
    {
        public AppRestart Restart { get; private set; }

        /// <summary>No manifest: every default.</summary>
        public static AppManifest Default => new AppManifest();

        public static bool TryParse(string text, out AppManifest manifest, out string error)
        {
            manifest = new AppManifest();
            error = string.Empty;
            var seen = false;
            var lines = text.Split('\n');
            for (var number = 0; number < lines.Length; number++)
            {
                var line = lines[number];
                var comment = FirstComment(line);
                if (comment >= 0)
                    line = line.Substring(0, comment);
                line = line.Trim();
                if (line.Length == 0)
                    continue;
                var equals = line.IndexOf('=');
                if (equals <= 0)
                    return Fail("line " + (number + 1).ToString() + " is not 'key = value'", out error);
                var key = line.Substring(0, equals).Trim();
                var value = line.Substring(equals + 1).Trim();
                if (key != "restart")
                    return Fail("an unknown key '" + key + "'", out error);
                if (seen)
                    return Fail("'restart' appears twice", out error);
                seen = true;
                if (value == "on-crash")
                    manifest.Restart = AppRestart.OnCrash;
                else if (value != "never")
                    return Fail("a bad restart value '" + value + "'", out error);
            }

            return true;
        }

        private static int FirstComment(string line)
        {
            for (var i = 0; i < line.Length; i++)
            {
                if (line[i] == ';' || line[i] == '#')
                    return i;
            }

            return -1;
        }

        private static bool Fail(string text, out string error)
        {
            error = text;
            return false;
        }
    }
}
