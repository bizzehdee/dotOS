#nullable enable
using System;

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

    /// <summary>The services an app may ask for (#59): a client's capability to each.</summary>
    [Flags]
    internal enum AppServices
    {
        None = 0,
        Time = 1,
        Console = 2,

        /// <summary>As a subscriber: it reads input, never feeds it.</summary>
        Input = 4,

        /// <summary>Outwards only (#90): it opens connections, and hears from whom it wrote to.</summary>
        Network = 8,
    }

    /// <summary>
    /// An app's manifest (#58, #59), the <c>&lt;program&gt;.manifest</c> beside it in the initrd and covered by its signature:
    /// <c>key = value</c> lines with <c>;</c> or <c>#</c> comments, in the drivers' form.
    /// <list type="bullet">
    /// <item><c>services</c>: <c>time</c>, <c>console</c>, <c>input</c>, <c>network</c>, comma-separated; none by default.</item>
    /// <item><c>memory_mib</c>, <c>threads</c>, <c>capabilities</c>: its quota; 16, 16 and 64 by default.</item>
    /// <item><c>restart</c>: <c>never</c> (the default) or <c>on-crash</c>.</item>
    /// <item><c>config.&lt;key&gt;</c>: a setting (#60), which the Config subsystem checks when its section is made.</item>
    /// </list>
    /// Anything else is refused, so a typo never passes as a default. What it may ask for is bounded by
    /// <see cref="AppPolicy"/>. Pure: tested on the host.
    /// </summary>
    internal sealed class AppManifest
    {
        public const ulong DefaultMemoryMiB = 16;
        public const ulong DefaultThreads = 16;
        public const ulong DefaultCapabilities = 64;
        private const ulong MaxNumber = 1UL << 20;

        public AppRestart Restart { get; private set; }

        public AppServices Services { get; private set; }

        public ulong MemoryMiB { get; private set; } = DefaultMemoryMiB;

        public ulong Threads { get; private set; } = DefaultThreads;

        public ulong Capabilities { get; private set; } = DefaultCapabilities;

        /// <summary>The manifest's text, the schema of the app's Config section (#60).</summary>
        public string Text { get; private set; } = string.Empty;

        /// <summary>No manifest: every default.</summary>
        public static AppManifest Default => new AppManifest();

        public static bool TryParse(string text, out AppManifest manifest, out string error)
        {
            manifest = new AppManifest { Text = text };
            error = string.Empty;
            var seen = new System.Collections.Generic.List<string>();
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
                if (seen.Contains(key))
                    return Fail("'" + key + "' appears twice", out error);
                seen.Add(key);
                var problem = Apply(manifest, key, value);
                if (problem.Length != 0)
                    return Fail(problem, out error);
            }

            return true;
        }

        private static string Apply(AppManifest manifest, string key, string value)
        {
            switch (key)
            {
                case "restart":
                    if (value == "on-crash")
                        manifest.Restart = AppRestart.OnCrash;
                    else if (value != "never")
                        return "a bad restart value '" + value + "'";
                    return string.Empty;
                case "services":
                    var items = value.Split(',');
                    for (var i = 0; i < items.Length; i++)
                    {
                        var item = items[i].Trim();
                        var service = item == "time" ? AppServices.Time : item == "console" ? AppServices.Console : item == "input" ? AppServices.Input : item == "network" ? AppServices.Network : AppServices.None;
                        if (service == AppServices.None)
                            return "an unknown service '" + item + "'";
                        if ((manifest.Services & service) != 0)
                            return "the service '" + item + "' appears twice";
                        manifest.Services |= service;
                    }

                    return string.Empty;
                case "memory_mib":
                    return Number(value, out var memory) ? Set(() => manifest.MemoryMiB = memory) : "a bad memory_mib value";
                case "threads":
                    return Number(value, out var threads) ? Set(() => manifest.Threads = threads) : "a bad threads value";
                case "capabilities":
                    return Number(value, out var capabilities) ? Set(() => manifest.Capabilities = capabilities) : "a bad capabilities value";
                default:
                    return key.StartsWith("config.") && key.Length > 7 ? string.Empty : "an unknown key '" + key + "'";
            }
        }

        private static string Set(Action apply)
        {
            apply();
            return string.Empty;
        }

        // 1 to 2^20, decimal digits only.
        private static bool Number(string text, out ulong value)
        {
            value = 0;
            if (text.Length == 0 || text.Length > 7)
                return false;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] < '0' || text[i] > '9')
                    return false;
                value = value * 10 + (ulong)(text[i] - '0');
            }

            return value >= 1 && value <= MaxNumber;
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

    /// <summary>
    /// What any app may hold (#59), built into ApiNative: client capabilities to Time and Console and a subscriber's to
    /// Input, and Network outwards (#90), besides its ApiNative endpoint and Name identity (no source or admin role, no Device or Process, which the
    /// manifest cannot even name); at most <see cref="MaxMemoryMiB"/>, <see cref="MaxThreads"/> and
    /// <see cref="MaxCapabilities"/>. Pure: tested on the host.
    /// </summary>
    internal static class AppPolicy
    {
        public const ulong MaxMemoryMiB = 64;
        public const ulong MaxThreads = 32;
        public const ulong MaxCapabilities = 256;

        /// <summary>Why <paramref name="manifest"/> asks for more than policy allows, or null.</summary>
        public static string? Refusal(AppManifest manifest)
        {
            if (manifest.MemoryMiB > MaxMemoryMiB)
                return "it asks for " + manifest.MemoryMiB.ToString() + " MiB, over the " + MaxMemoryMiB.ToString() + " MiB an app may have";
            if (manifest.Threads > MaxThreads)
                return "it asks for " + manifest.Threads.ToString() + " threads, over the " + MaxThreads.ToString() + " an app may have";
            if (manifest.Capabilities > MaxCapabilities)
                return "it asks for " + manifest.Capabilities.ToString() + " capabilities, over the " + MaxCapabilities.ToString() + " an app may have";
            return null;
        }
    }
}
