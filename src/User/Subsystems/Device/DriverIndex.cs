using DotOS.Processes;
using System;
#nullable enable

using DotOS.Drivers;

namespace DotOS.DeviceSubsystem
{
    /// <summary>A driver package Device accepted (#51): signed, parsed, of this ABI and architecture.</summary>
    internal sealed class IndexedDriver
    {
        public IndexedDriver(string name, string version, string[] matches, DriverResources allowed, string elf, DriverKind kind = DriverKind.Device,
            DriverFeeds feeds = DriverFeeds.None)
        {
            Kind = kind;
            Feeds = feeds;
            Name = name;
            Version = version;
            Matches = matches;
            Allowed = allowed;
            Elf = elf;
        }

        public string Name { get; }

        /// <summary>A bus driver (#52) also gets its node's firmware tables and bus range.</summary>
        public DriverKind Kind { get; }

        /// <summary>The subsystems it feeds (#55): their capabilities go to it with each device.</summary>
        public DriverFeeds Feeds { get; }

        public string Version { get; }

        public string[] Matches { get; }

        /// <summary>Its devices are interfaces of USB devices (#82), of which there can be many.</summary>
        public bool IsOfUsb => Matches.Length != 0 && Matches[0].StartsWith("usb", StringComparison.Ordinal);

        /// <summary>The most it may be granted: its manifest's <c>capabilities</c>.</summary>
        public DriverResources Allowed { get; }

        /// <summary>Its ELF's member in the archive.</summary>
        public string Elf { get; }

        /// <summary>Each device has an instance of its own (#76): what brings one down leaves the others.</summary>
        public bool IsPerDevice { get; set; }

        /// <summary>It drives disks (#70): only a caller with <c>ServiceRoles.Storage</c> gets a session to its devices.</summary>
        public bool ProvidesBlockDevices { get; set; }

        /// <summary>It drives network cards (#86): only a caller with <c>ServiceRoles.Network</c> gets a session to its devices.</summary>
        public bool ProvidesNetDevices { get; set; }

        /// <summary>Its clients send it buffers of their own (#215).</summary>
        public bool ProvidesByteStreams { get; set; }

        /// <summary>It drives displays (#94): only Display gets a session to its devices.</summary>
        public bool ProvidesDisplays { get; set; }

        /// <summary>The role that a caller needs for a session to its devices (#70, #75, #86, #94); 0 when any will do.</summary>
        public ulong ClientRole => ProvidesDisplays ? DotOS.Interfaces.ServiceRoles.Display : ProvidesBlockDevices ? DotOS.Interfaces.ServiceRoles.Storage : ProvidesNetDevices ? DotOS.Interfaces.ServiceRoles.Network : Kind == DriverKind.FileSystem ? DotOS.Interfaces.ServiceRoles.FileSystem : 0;

        /// <summary>
        /// The name for a device it publishes, <c>&lt;driver&gt;.&lt;n&gt;</c> (#51), with the lowest <c>n</c> no current device
        /// has (#57): a device that goes and comes back gets the name it had, as at boot.
        /// </summary>
        public string NameFor(Func<string, bool> taken)
        {
            for (var n = 0; ; n++)
            {
                var name = Name + "." + n.ToString();
                if (!taken(name))
                    return name;
            }
        }

        /// <summary>Its manifest's text (#60): the schema of its Config section.</summary>
        public string ManifestText { get; set; } = string.Empty;

        /// <summary>From the initrd (#80): what the disk has by its name is not looked at, and only a new system replaces it.</summary>
        public bool IsBoot { get; set; }

        /// <summary>It refused a device since it was last loaded (#153): a restarted subsystem it feeds has it try again.</summary>
        public bool RefusedDevice { get; set; }

        /// <summary>When it is restarted after a crash (#58: the policy every supervisor shares).</summary>
        public RestartPolicy Restarts { get; } = new RestartPolicy();
    }

    /// <summary>
    /// The drivers Device may load (#51, plan §8.1 step 1), and which one a device node gets: of every driver with a match
    /// key the node has, the most specific match wins (a vendor and device, an ACPI or device-tree id, over a class; a
    /// longer class over a shorter), then the newest version, then the name. Pure: tested on the host.
    /// </summary>
    internal sealed class DriverIndex
    {
        public const int MaxDrivers = 64;

        private readonly IndexedDriver[] _drivers = new IndexedDriver[MaxDrivers];

        public int Count { get; private set; }

        public IndexedDriver At(int index) => _drivers[index];

        public bool Add(IndexedDriver driver)
        {
            if (Count == MaxDrivers || Find(driver.Name) != null)
                return false;
            _drivers[Count++] = driver;
            return true;
        }

        /// <summary>Adds it, or puts it in the place of the one with its name (#80); false when there is no room.</summary>
        public bool Put(IndexedDriver driver)
        {
            for (var i = 0; i < Count; i++)
            {
                if (_drivers[i].Name != driver.Name)
                    continue;
                _drivers[i] = driver;
                return true;
            }

            return Add(driver);
        }

        public IndexedDriver? Find(string name)
        {
            for (var i = 0; i < Count; i++)
            {
                if (_drivers[i].Name == name)
                    return _drivers[i];
            }

            return null;
        }

        /// <summary>The driver for a node with <paramref name="keys"/>, and the key it matched; null when none matches.</summary>
        public IndexedDriver? Best(string[] keys, out string matched)
        {
            matched = string.Empty;
            IndexedDriver? best = null;
            var bestScore = 0;
            for (var i = 0; i < Count; i++)
            {
                var driver = _drivers[i];
                foreach (var key in keys)
                {
                    if (!Contains(driver.Matches, key))
                        continue;
                    var score = Specificity(key);
                    if (best == null || score > bestScore
                        || (score == bestScore && CompareVersions(driver.Version, best.Version) > 0)
                        || (score == bestScore && CompareVersions(driver.Version, best.Version) == 0 && string.CompareOrdinal(driver.Name, best.Name) < 0))
                    {
                        best = driver;
                        bestScore = score;
                        matched = key;
                    }
                }
            }

            return best;
        }

        /// <summary>How specific a match key is: an exact device beats any class; a class with more fields beats one with fewer.</summary>
        public static int Specificity(string key)
        {
            if (key.StartsWith("pci-class:") || key.StartsWith("usb-class:"))
            {
                var fields = 0;
                for (var i = 0; i < key.Length; i++)
                {
                    if (key[i] == ':')
                        fields++;
                }

                return fields;
            }

            // What a partition table says of a volume, against what is on it (#75).
            return key.StartsWith("fs-type:") ? 5 : 10;
        }

        /// <summary>Major, minor and patch compared as numbers; a malformed version is older than any well-formed one.</summary>
        public static int CompareVersions(string a, string b)
        {
            var left = Parse(a);
            var right = Parse(b);
            for (var i = 0; i < 3; i++)
            {
                if (left[i] != right[i])
                    return left[i] < right[i] ? -1 : 1;
            }

            return 0;
        }

        private static long[] Parse(string version)
        {
            var parts = Malformed();
            var part = 0;
            long value = 0;
            var digits = 0;
            for (var i = 0; i <= version.Length; i++)
            {
                if (i < version.Length && version[i] >= '0' && version[i] <= '9' && digits < 9)
                {
                    value = value * 10 + (version[i] - '0');
                    digits++;
                    continue;
                }

                if (digits == 0 || part == 3 || (i < version.Length && version[i] != '.'))
                    return Malformed();
                parts[part++] = value;
                value = 0;
                digits = 0;
            }

            return part == 3 ? parts : Malformed();
        }

        // A version that is no version: older than any well-formed one. Filled by hand: a constant array initializer needs
        // RuntimeHelpers.InitializeArray, which the safe corlib surface does not offer.
        private static long[] Malformed()
        {
            var parts = new long[3];
            parts[0] = parts[1] = parts[2] = -1;
            return parts;
        }

        private static bool Contains(string[] values, string value)
        {
            foreach (var candidate in values)
            {
                if (candidate == value)
                    return true;
            }

            return false;
        }
    }
}
