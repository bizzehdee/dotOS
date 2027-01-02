#nullable enable
using System;
using DotOS.Interfaces;

namespace DotOS.ApiNative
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

        /// <summary>Windows on the screen, with what is typed into them (#95). Bit 4 was all input of the system.</summary>
        Gui = 8,
    }

    /// <summary>
    /// An app's manifest (#58, #59), the <c>&lt;program&gt;.manifest</c> beside it in the initrd and covered by its signature:
    /// <c>key = value</c> lines with <c>;</c> or <c>#</c> comments, in the drivers' form.
    /// <list type="bullet">
    /// <item><c>services</c>: <c>time</c>, <c>console</c>, <c>gui</c>, comma-separated; none by default.</item>
    /// <item><c>network</c>: with whom it may talk (#91): <c>machine</c>, <c>local</c>, <c>internet</c>, comma-separated; nobody by default.</item>
    /// <item><c>listen</c>: at which ports those may begin, such as <c>tcp/8080, udp/5353</c>.</item>
    /// <item><c>data</c>: what it does with files besides reading its own (#227): <c>write</c>, <c>shared-read</c>, <c>shared-write</c>, comma-separated; nothing by default.</item>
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

        /// <summary>As much of one as the system reads.</summary>
        public const int MaxBytes = 4096;

        private static readonly string[] s_reaches = { "machine", "local", "internet" };       // in the order of the bits

        public AppRestart Restart { get; private set; }

        public AppServices Services { get; private set; }

        public ulong MemoryMiB { get; private set; } = DefaultMemoryMiB;

        public ulong Threads { get; private set; } = DefaultThreads;

        public ulong Capabilities { get; private set; } = DefaultCapabilities;

        /// <summary>With whom it may talk (#91), without <see cref="AppAccess.Listen"/>.</summary>
        public AppAccess Network { get; private set; }

        /// <summary>Where those may begin, as <see cref="ListenPorts"/> has them, in order.</summary>
        public byte[] Ports { get; private set; } = new byte[0];

        /// <summary>What it may do with files besides reading its own (#227).</summary>
        public AppPermissions Files { get; private set; }

        /// <summary>What of it the owner can refuse (#213).</summary>
        public AppPermissions Permissions => ((Services & AppServices.Time) != 0 ? AppPermissions.Time : AppPermissions.None)
            | ((Services & AppServices.Console) != 0 ? AppPermissions.Console : AppPermissions.None)
            | ((Services & AppServices.Gui) != 0 ? AppPermissions.Gui : AppPermissions.None)
            | PermissionList.Of(Network)
            | Files
            | (Ports.Length != 0 ? AppPermissions.Listen : AppPermissions.None);

        /// <summary>The ports as text, such as <c>TCP 8080 and UDP 5353</c>.</summary>
        public string PortsText
        {
            get
            {
                var text = string.Empty;
                for (var i = 0; i < Ports.Length; i += ListenPorts.EntryBytes)
                    text += (i == 0 ? string.Empty : i + ListenPorts.EntryBytes == Ports.Length ? " and " : ", ") + (Ports[i] == ListenPorts.Tcp ? "TCP " : "UDP ")
                        + ((Ports[i + 1] << 8) | Ports[i + 2]).ToString();
                return text;
            }
        }

        /// <summary>All of it as text, the same for manifests that say the same.</summary>
        public string NetworkText
        {
            get
            {
                var text = string.Empty;
                for (var i = 0; i < s_reaches.Length; i++)
                {
                    if ((Network & (AppAccess)(1 << i)) != 0)
                        text += (text.Length == 0 ? string.Empty : ", ") + s_reaches[i];
                }

                return Ports.Length == 0 ? text : text + "; " + PortsText;
            }
        }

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

            return manifest.Ports.Length == 0 || manifest.Network != AppAccess.None || Fail("'listen' needs 'network' to say to whom", out error);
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
                        var service = item == "time" ? AppServices.Time : item == "console" ? AppServices.Console : item == "gui" ? AppServices.Gui : AppServices.None;
                        if (service == AppServices.None)
                            return "an unknown service '" + item + "'";
                        if ((manifest.Services & service) != 0)
                            return "the service '" + item + "' appears twice";
                        manifest.Services |= service;
                    }

                    return string.Empty;
                case "network":
                    var reaches = value.Split(',');
                    for (var i = 0; i < reaches.Length; i++)
                    {
                        var name = reaches[i].Trim();
                        var bit = AppAccess.None;
                        for (var j = 0; j < s_reaches.Length; j++)
                            bit |= s_reaches[j] == name ? (AppAccess)(1 << j) : AppAccess.None;
                        if (bit == AppAccess.None)
                            return "an unknown network '" + name + "'";
                        if ((manifest.Network & bit) != 0)
                            return "the network '" + name + "' appears twice";
                        manifest.Network |= bit;
                    }

                    return string.Empty;
                case "data":
                    var uses = value.Split(',');
                    for (var i = 0; i < uses.Length; i++)
                    {
                        var use = uses[i].Trim();
                        var permission = use == "write" ? AppPermissions.DataWrite : use == "shared-read" ? AppPermissions.SharedRead
                            : use == "shared-write" ? AppPermissions.SharedWrite : AppPermissions.None;
                        if (permission == AppPermissions.None)
                            return "an unknown use of data '" + use + "'";
                        if ((manifest.Files & permission) != 0)
                            return "the use of data '" + use + "' appears twice";
                        manifest.Files |= permission;
                    }

                    return string.Empty;
                case "listen":
                    return Listen(manifest, value.Split(','));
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

        private static string Listen(AppManifest manifest, string[] items)
        {
            if (items.Length > ListenPorts.Most)
                return "more than " + ListenPorts.Most.ToString() + " ports";
            var entries = new int[items.Length];
            for (var i = 0; i < items.Length; i++)
            {
                var item = items[i].Trim();
                var isTcp = item.StartsWith("tcp/");
                if ((!isTcp && !item.StartsWith("udp/")) || !Number(item.Substring(4), out var port) || port > ushort.MaxValue)
                    return "a bad port '" + item + "'";
                var entry = ((isTcp ? ListenPorts.Tcp : ListenPorts.Udp) << 16) | (int)port;
                var at = i;
                for (; at > 0 && entries[at - 1] >= entry; at--)
                {
                    if (entries[at - 1] == entry)
                        return "the port '" + item + "' appears twice";
                    entries[at] = entries[at - 1];
                }

                entries[at] = entry;
            }

            var ports = new byte[items.Length * ListenPorts.EntryBytes];
            for (var i = 0; i < entries.Length; i++)
            {
                ports[i * ListenPorts.EntryBytes] = (byte)(entries[i] >> 16);
                ports[(i * ListenPorts.EntryBytes) + 1] = (byte)(entries[i] >> 8);
                ports[(i * ListenPorts.EntryBytes) + 2] = (byte)entries[i];
            }

            manifest.Ports = ports;
            return string.Empty;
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
    /// What any app may hold (#59), built into ApiNative: client capabilities to Time and Console, besides its ApiNative endpoint and Name identity (no source or admin role, no Device or Process, which the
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
