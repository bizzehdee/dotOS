using DotOS.Crypto;
using DotOS.Drivers;
using DotOS.Processes;
using DotOS.User.Runtime;

namespace DotOS.DeviceSubsystem
{
    /// <summary>
    /// Device's driver index from an archive of packages (#51, plan §8.1): each <c>drivers/&lt;name&gt;/</c> package is
    /// indexed only if its signature record verifies over its ELF and manifest with the trusted key (<c>dotos-build.pub</c>
    /// in the same archive), its manifest parses, its ABI is this system's and it names this architecture. Every refusal
    /// is logged with its reason.
    /// </summary>
    internal static class Packages
    {
        private const string DriversPrefix = "drivers/";
        private const string ManifestName = "/driver.manifest";
        private const string KeyMember = "dotos-build.pub";      // the build key's public half, which build.sh puts in the initrd
        private const int MaxElfBytes = 32 * 1024 * 1024;
        private const int MaxSmallBytes = 64 * 1024;

        /// <summary>The trusted key in the initrd; null when it holds none.</summary>
        public static P384PublicKey KeyIn(ProgramArchive archive)
        {
            var text = Text(archive.Read(KeyMember, MaxSmallBytes));
            return text == null ? null : P384PublicKey.FromPem(text);
        }

        /// <summary>
        /// Why the driver <paramref name="name"/> in an archive of its own (#80) may not be used, or null, and then <paramref name="driver"/> describes
        /// it. The archive must be memory that nobody else can write to.
        /// </summary>
        public static string Refusal(ProgramArchive archive, string name, P384PublicKey key, out IndexedDriver driver)
        {
            var refusal = Check(archive, DriversPrefix + name, key, Platform.Architecture, out driver);
            if (refusal == null && driver.Name != name)
                refusal = "it is the driver " + driver.Name;
            if (refusal != null)
                driver = null;
            return refusal;
        }

        /// <param name="audit">Called with each package indexed or refused (#60: Device's audit events); may be null.</param>
        public static DriverIndex BuildIndex(ProgramArchive archive, System.Action<string> audit = null)
        {
            var index = new DriverIndex();
            var key = KeyIn(archive);
            if (key == null)
            {
                Debug.Print("no trusted key in the initrd: no driver can be loaded");
                return index;
            }

            var architecture = Platform.Architecture;
            foreach (var member in archive.Names(DriversPrefix))
            {
                if (!member.EndsWith(ManifestName))
                    continue;
                var package = member.Substring(0, member.Length - ManifestName.Length);
                var reason = Check(archive, package, key, architecture, out var driver);
                if (reason == null)
                    driver.IsBoot = true;
                if (reason == null && !index.Add(driver))
                    reason = "the index is full, or another package has its name";
                Debug.Print(reason == null
                    ? "indexed " + driver.Name + " " + driver.Version
                    : "refused " + package + ": " + reason);
                audit?.Invoke(reason == null ? "indexed driver " + driver.Name + " " + driver.Version : "refused driver package " + package + ": " + reason);
            }

            return index;
        }

        // Null when the package may be indexed (and `driver` describes it); otherwise why not.
        private static string Check(ProgramArchive archive, string package, P384PublicKey key, string architecture, out IndexedDriver driver)
        {
            driver = null;
            var elfName = package + "/driver.elf";
            var manifest = archive.Read(package + ManifestName, MaxSmallBytes);
            var signature = archive.Read(elfName + ".sig", MaxSmallBytes);
            var elf = archive.Read(elfName, MaxElfBytes);
            if (manifest == null || signature == null || elf == null)
                return "the package lacks its ELF, signature or manifest";
            var failure = DriverSignature.Failure(elf, manifest, signature, key);
            if (failure != null)
                return failure;
            var text = Text(manifest);
            if (text == null || !DriverManifest.TryParse(text, out var parsed, out var error))
                return "the manifest does not parse";
            if (!DriverAbi.Accepts(parsed.Abi))
                return "driver ABI " + parsed.Abi + " is not this system's";
            if (!parsed.Architectures.Contains(architecture))
                return "it is not built for " + architecture;
            driver = new IndexedDriver(parsed.Name, parsed.Version, parsed.Matches.ToArray(), parsed.Capabilities, elfName, parsed.Kind, parsed.Feeds)
            {
                ManifestText = text,
                IsPerDevice = parsed.Instances == DriverInstances.PerDevice,
                ProvidesBlockDevices = parsed.Interfaces.Contains(nameof(DotOS.Interfaces.IBlockDevice)),
                ProvidesDisplays = parsed.Interfaces.Contains(nameof(DotOS.Interfaces.IDisplayDevice)),
                ProvidesByteStreams = parsed.Interfaces.Contains(nameof(DotOS.Interfaces.IByteStream)),
                ProvidesNetDevices = parsed.Interfaces.Contains(nameof(DotOS.Interfaces.INetDevice)),
            };
            return null;
        }

        // 7-bit text, or null.
        private static string Text(byte[] bytes)
        {
            if (bytes == null)
                return null;
            var chars = new char[bytes.Length];
            for (var i = 0; i < bytes.Length; i++)
            {
                if (bytes[i] > 0x7F)
                    return null;
                chars[i] = (char)bytes[i];
            }

            return new string(chars);
        }
    }
}
