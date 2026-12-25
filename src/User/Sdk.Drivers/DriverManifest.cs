using System.Collections.Generic;
using System.Text;

namespace DotKernel.Drivers
{
    /// <summary>
    /// A driver package's <c>driver.manifest</c> (#50, plan §8.1): <c>key = value</c> lines, one <c>match</c> line per match
    /// key (a device-tree compatible holds commas) and comma-separated lists elsewhere, written at build time by
    /// dk-manifest from the driver's attributes and read by the Device subsystem. <see cref="TryParse"/> is strict: every
    /// known key at most once and no other, every value checked against its grammar, and limits on size and match keys,
    /// since a manifest decides what hardware a driver may be given. Pure: compiled into DotKernel.Drivers, dk-manifest and
    /// tests/Host.
    /// </summary>
    public sealed class DriverManifest
    {
        public const int MaxBytes = 16 * 1024;
        public const int MaxMatches = 64;
        public const int MaxNameLength = 64;

        private static readonly string[] KnownArchitectures = { "x64", "arm64", "riscv64" };

        public string Name { get; set; } = string.Empty;

        /// <summary>major.minor.patch.</summary>
        public string Version { get; set; } = string.Empty;

        /// <summary>The driver ABI it was built for, major.minor (<see cref="DriverAbi"/>).</summary>
        public string Abi { get; set; } = string.Empty;

        public DriverKind Kind { get; set; }

        public DriverInstances Instances { get; set; }

        /// <summary>The architectures the package holds an ELF for.</summary>
        public List<string> Architectures { get; } = new List<string>();

        /// <summary>The device interfaces it serves, by type name.</summary>
        public List<string> Interfaces { get; } = new List<string>();

        public bool BootStart { get; set; }

        /// <summary>Match keys, such as <c>pci:1af4:1042</c> or <c>dt:arm,pl011</c>.</summary>
        public List<string> Matches { get; } = new List<string>();

        /// <summary>
        /// Its settings (#60), each a line <c>config.&lt;key&gt; = int|bool|string &lt;default&gt;</c>: the schema of its Config
        /// section, which the Config subsystem checks when it makes the section.
        /// </summary>
        public List<string> Settings { get; } = new List<string>();

        /// <summary>The most hardware access it may ever be granted.</summary>
        public DriverResources Capabilities { get; set; }

        /// <summary>The subsystems the driver feeds (the manifest's <c>feeds</c>, #55).</summary>
        public DriverFeeds Feeds { get; set; }

        /// <summary>The manifest as text, in a fixed order.</summary>
        public string Write()
        {
            var text = new StringBuilder();
            Line(text, "name", Name);
            Line(text, "version", Version);
            Line(text, "abi", Abi);
            Line(text, "kind", KindText(Kind));
            Line(text, "instances", Instances == DriverInstances.PerDevice ? "per-device" : "shared");
            Line(text, "arch", string.Join(", ", Architectures.ToArray()));
            Line(text, "interfaces", string.Join(", ", Interfaces.ToArray()));
            Line(text, "boot_start", BootStart ? "true" : "false");
            for (var i = 0; i < Matches.Count; i++)
                Line(text, "match", Matches[i]);
            Line(text, "capabilities", CapabilitiesText(Capabilities));
            if (Feeds != DriverFeeds.None)
                Line(text, "feeds", FeedsText(Feeds));
            for (var i = 0; i < Settings.Count; i++)
                text.Append(Settings[i]).Append('\n');
            return text.ToString();
        }

        /// <summary>
        /// Parses and checks <paramref name="text"/>; on failure <paramref name="error"/> names the first rule broken and
        /// <paramref name="manifest"/> is empty.
        /// </summary>
        public static bool TryParse(string text, out DriverManifest manifest, out string error)
        {
            manifest = new DriverManifest();
            error = Parse(text, manifest);
            if (error.Length == 0)
                error = Check(manifest);
            if (error.Length == 0)
                return true;
            manifest = new DriverManifest();
            return false;
        }

        /// <summary>1-64 of a-z, 0-9 and '-', starting and ending with a letter or digit.</summary>
        public static bool IsValidName(string name)
        {
            if (name == null || name.Length == 0 || name.Length > MaxNameLength || name[0] == '-' || name[name.Length - 1] == '-')
                return false;
            for (var i = 0; i < name.Length; i++)
            {
                if (!IsLowerOrDigit(name[i]) && name[i] != '-')
                    return false;
            }

            return true;
        }

        /// <summary>major.minor.patch, each 0-99999 without leading zeros.</summary>
        public static bool IsValidVersion(string version) => IsDottedNumbers(version, 3);

        /// <summary>Whether <paramref name="match"/> is a well-formed match key of any kind.</summary>
        public static bool IsValidMatch(string match)
        {
            if (match == null)
                return false;
            if (match.StartsWith("pci-class:"))
                return IsHexFields(match.Substring(10), 2, 3);
            if (match.StartsWith("usb-class:"))
                return IsHexFields(match.Substring(10), 2, 3);
            if (match.StartsWith("pci:"))
                return IsHexFields(match.Substring(4), 4, 2);
            if (match.StartsWith("usb:"))
                return IsHexFields(match.Substring(4), 4, 2);
            if (match.StartsWith("acpi:"))
                return IsAcpiId(match.Substring(5));
            if (match.StartsWith("dt:"))
                return IsCompatible(match.Substring(3));
            if (match.StartsWith("fs:"))
                return IsFileSystem(match.Substring(3));
            if (match.StartsWith("fs-type:"))
                return IsPartitionType(match.Substring(8));
            if (match.StartsWith("bus:"))
                return IsBusName(match.Substring(4));
            return false;
        }

        // #52: a bus node's name, 1-32 of a-z, 0-9 and '-'.
        private static bool IsBusName(string name)
        {
            if (name.Length == 0 || name.Length > 32)
                return false;
            for (var i = 0; i < name.Length; i++)
            {
                var c = name[i];
                if (!(c >= 'a' && c <= 'z') && !(c >= '0' && c <= '9') && c != '-')
                    return false;
            }

            return true;
        }

        private static string Parse(string text, DriverManifest manifest)
        {
            if (text == null || text.Length > MaxBytes)
                return "longer than " + MaxBytes.ToString() + " bytes";
            var seen = new List<string>();
            var lines = text.Split('\n');
            for (var n = 0; n < lines.Length; n++)
            {
                var line = lines[n];
                var comment = FirstComment(line);
                if (comment >= 0)
                    line = line.Substring(0, comment);
                line = line.Trim();
                if (line.Length == 0)
                    continue;
                var equals = line.IndexOf('=');
                if (equals <= 0)
                    return "line " + (n + 1).ToString() + " is not 'key = value'";
                var key = line.Substring(0, equals).Trim();
                var value = line.Substring(equals + 1).Trim();
                // match is the one key that repeats, one match key per line: a device-tree compatible holds commas.
                if (seen.Contains(key) && key != "match")
                    return "'" + key + "' appears twice";
                if (!seen.Contains(key))
                    seen.Add(key);
                var problem = Apply(manifest, key, value);
                if (problem.Length != 0)
                    return problem;
            }

            string[] required = { "name", "version", "abi", "kind", "arch" };
            for (var i = 0; i < required.Length; i++)
            {
                if (!seen.Contains(required[i]))
                    return "no '" + required[i] + "'";
            }

            return string.Empty;
        }

        private static string Apply(DriverManifest manifest, string key, string value)
        {
            switch (key)
            {
                case "name":
                    manifest.Name = value;
                    return IsValidName(value) ? string.Empty : "a bad name";
                case "version":
                    manifest.Version = value;
                    return IsValidVersion(value) ? string.Empty : "a bad version";
                case "abi":
                    manifest.Abi = value;
                    return IsDottedNumbers(value, 2) ? string.Empty : "a bad abi";
                case "kind":
                    if (value == "device")
                        manifest.Kind = DriverKind.Device;
                    else if (value == "bus")
                        manifest.Kind = DriverKind.Bus;
                    else if (value == "filesystem")
                        manifest.Kind = DriverKind.FileSystem;
                    else
                        return "a bad kind";
                    return string.Empty;
                case "instances":
                    if (value == "shared")
                        manifest.Instances = DriverInstances.Shared;
                    else if (value == "per-device")
                        manifest.Instances = DriverInstances.PerDevice;
                    else
                        return "a bad instances value";
                    return string.Empty;
                case "boot_start":
                    if (value != "true" && value != "false")
                        return "a bad boot_start";
                    manifest.BootStart = value == "true";
                    return string.Empty;
                case "arch":
                    return List(value, manifest.Architectures, KnownArchitecture, 3, "an unknown architecture");
                case "interfaces":
                    return List(value, manifest.Interfaces, IsIdentifier, MaxMatches, "a bad interface name");
                case "match":
                    if (!IsValidMatch(value))
                        return "a bad match key '" + value + "'";
                    if (manifest.Matches.Contains(value))
                        return "a repeated match key '" + value + "'";
                    if (manifest.Matches.Count >= MaxMatches)
                        return "more than " + MaxMatches.ToString() + " match keys";
                    manifest.Matches.Add(value);
                    return string.Empty;
                case "capabilities":
                    var items = new List<string>();
                    var problem = List(value, items, IsResource, 5, "an unknown capability");
                    if (problem.Length != 0)
                        return problem;
                    manifest.Capabilities = DriverResources.None;
                    for (var i = 0; i < items.Count; i++)
                        manifest.Capabilities |= Resource(items[i]);
                    return string.Empty;
                case "feeds":
                    var fed = new List<string>();
                    var feedProblem = List(value, fed, IsFeed, 3, "an unknown subsystem to feed");
                    if (feedProblem.Length != 0)
                        return feedProblem;
                    manifest.Feeds = DriverFeeds.None;
                    for (var i = 0; i < fed.Count; i++)
                        manifest.Feeds |= fed[i] == "input" ? DriverFeeds.Input : fed[i] == "time" ? DriverFeeds.Time : DriverFeeds.Console;
                    return string.Empty;
                default:
                    if (!key.StartsWith("config.") || key.Length == 7)
                        return "an unknown key '" + key + "'";
                    manifest.Settings.Add(key + " = " + value);
                    return string.Empty;
            }
        }

        // A comma-separated list into `into`: each item checked, no duplicates, at most `limit`. Empty means none.
        private static string List(string value, List<string> into, System.Func<string, bool> valid, int limit, string bad)
        {
            if (value.Length == 0)
                return string.Empty;
            var items = value.Split(',');
            for (var i = 0; i < items.Length; i++)
            {
                var item = items[i].Trim();
                if (!valid(item))
                    return bad + " '" + item + "'";
                if (into.Contains(item))
                    return "a repeated item '" + item + "'";
                if (into.Count >= limit)
                    return "too many items";
                into.Add(item);
            }

            return string.Empty;
        }

        // Rules across keys: what each kind must match against.
        private static string Check(DriverManifest manifest)
        {
            if (manifest.Architectures.Count == 0)
                return "no architecture";
            for (var i = 0; i < manifest.Matches.Count; i++)
            {
                var isFileSystem = manifest.Matches[i].StartsWith("fs:") || manifest.Matches[i].StartsWith("fs-type:");
                if (isFileSystem != (manifest.Kind == DriverKind.FileSystem))
                    return "a match key of the wrong kind for a " + KindText(manifest.Kind) + " driver";
            }

            return manifest.Matches.Count == 0 ? "no match key" : string.Empty;
        }

        private static void Line(StringBuilder text, string key, string value)
        {
            text.Append(key);
            text.Append(" = ");
            text.Append(value);
            text.Append('\n');
        }

        private static string KindText(DriverKind kind) => kind == DriverKind.Bus ? "bus" : kind == DriverKind.FileSystem ? "filesystem" : "device";

        private static string CapabilitiesText(DriverResources resources)
        {
            var items = new List<string>();
            if ((resources & DriverResources.Mmio) != 0)
                items.Add("mmio");
            if ((resources & DriverResources.Irq) != 0)
                items.Add("irq");
            if ((resources & DriverResources.Dma) != 0)
                items.Add("dma");
            if ((resources & DriverResources.IoPorts) != 0)
                items.Add("ioports");
            if ((resources & DriverResources.Firmware) != 0)
                items.Add("firmware");
            return string.Join(", ", items.ToArray());
        }

        private static bool IsFeed(string item) => item == "input" || item == "time" || item == "console";

        private static string FeedsText(DriverFeeds feeds)
        {
            var items = new List<string>();
            if ((feeds & DriverFeeds.Input) != 0)
                items.Add("input");
            if ((feeds & DriverFeeds.Time) != 0)
                items.Add("time");
            if ((feeds & DriverFeeds.Console) != 0)
                items.Add("console");
            return string.Join(", ", items.ToArray());
        }

        private static bool IsResource(string item) => item == "mmio" || item == "irq" || item == "dma" || item == "ioports" || item == "firmware";

        private static DriverResources Resource(string item) =>
            item == "mmio" ? DriverResources.Mmio : item == "irq" ? DriverResources.Irq : item == "dma" ? DriverResources.Dma
            : item == "ioports" ? DriverResources.IoPorts : DriverResources.Firmware;

        private static bool KnownArchitecture(string item)
        {
            for (var i = 0; i < KnownArchitectures.Length; i++)
            {
                if (KnownArchitectures[i] == item)
                    return true;
            }

            return false;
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

        // `count` numbers separated by dots, each 0-99999 without leading zeros.
        private static bool IsDottedNumbers(string text, int count)
        {
            if (text == null)
                return false;
            var parts = text.Split('.');
            if (parts.Length != count)
                return false;
            for (var i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                if (part.Length == 0 || part.Length > 5 || (part.Length > 1 && part[0] == '0'))
                    return false;
                for (var j = 0; j < part.Length; j++)
                {
                    if (part[j] < '0' || part[j] > '9')
                        return false;
                }
            }

            return true;
        }

        // `count` fields of exactly `digits` lowercase hex digits, separated by colons.
        private static bool IsHexFields(string text, int digits, int count)
        {
            var parts = text.Split(':');
            if (parts.Length != count)
                return false;
            for (var i = 0; i < parts.Length; i++)
            {
                if (parts[i].Length != digits)
                    return false;
                for (var j = 0; j < digits; j++)
                {
                    var c = parts[i][j];
                    if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                        return false;
                }
            }

            return true;
        }

        // An ACPI hardware id: PNP0303 (7: three letters, four hex digits) or ACPI0003 (8: four letters or digits, four hex).
        private static bool IsAcpiId(string id)
        {
            if (id.Length != 7 && id.Length != 8)
                return false;
            for (var i = 0; i < id.Length; i++)
            {
                var c = id[i];
                if (!((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')))
                    return false;
            }

            return true;
        }

        // A device-tree compatible string: 1-64 of a-z, 0-9 and , . _ + -.
        private static bool IsCompatible(string text)
        {
            if (text.Length == 0 || text.Length > MaxNameLength)
                return false;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (!IsLowerOrDigit(c) && c != ',' && c != '.' && c != '_' && c != '+' && c != '-')
                    return false;
            }

            return true;
        }

        private static bool IsFileSystem(string text)
        {
            if (text.Length == 0 || text.Length > 16)
                return false;
            for (var i = 0; i < text.Length; i++)
            {
                if (!IsLowerOrDigit(text[i]))
                    return false;
            }

            return true;
        }

        // #75: a GPT partition type's GUID, or an MBR one's two hex digits; lower case.
        private static bool IsPartitionType(string text)
        {
            if (text.Length != 2 && text.Length != 36)
                return false;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                var isDash = i == 8 || i == 13 || i == 18 || i == 23;
                if (isDash ? c != '-' : !((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                    return false;
            }

            return true;
        }

        private static bool IsIdentifier(string text)
        {
            if (text.Length == 0 || text.Length > 128 || (text[0] >= '0' && text[0] <= '9'))
                return false;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_'))
                    return false;
            }

            return true;
        }

        private static bool IsLowerOrDigit(char c) => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
    }

    /// <summary>
    /// The driver ABI (#50, plan §8.1): <c>src/Abi</c> and <c>src/User/Interfaces</c> as drivers see them, versioned
    /// major.minor. A minor version only adds methods, so a driver built for this major and an equal or lower minor loads; a
    /// different major, or a newer minor, is refused.
    /// </summary>
    public static class DriverAbi
    {
        public const int Major = 1;
        public const int Minor = 0;

        /// <summary>The version a driver built now records: "1.0".</summary>
        public static string Current => Major.ToString() + "." + Minor.ToString();

        /// <summary>Whether a driver built for ABI <paramref name="abi"/> may load on this system.</summary>
        public static bool Accepts(string abi)
        {
            if (abi == null)
                return false;
            var dot = abi.IndexOf('.');
            if (dot <= 0 || !TryNumber(abi.Substring(0, dot), out var major) || !TryNumber(abi.Substring(dot + 1), out var minor))
                return false;
            return major == Major && minor <= Minor;
        }

        private static bool TryNumber(string text, out int value)
        {
            value = 0;
            if (text.Length == 0 || text.Length > 5 || (text.Length > 1 && text[0] == '0'))
                return false;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] < '0' || text[i] > '9')
                    return false;
                value = value * 10 + (text[i] - '0');
            }

            return true;
        }
    }
}
