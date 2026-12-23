#nullable enable
using System.Collections.Generic;

namespace DotKernel.AcpiSubsystem.Devices
{
    /// <summary>One device to report (#65).</summary>
    internal sealed class FoundDevice
    {
        public FoundDevice(string path, List<string> ids, string? uid, Resources resources)
        {
            Path = path;
            Ids = ids;
            Uid = uid;
            Resources = resources;
        }

        public string Path { get; }

        public List<string> Ids { get; }

        public string? Uid { get; }

        public Resources Resources { get; }

        /// <summary>A PCI host bridge's configuration space, for its own buses only; null for any other device.</summary>
        public EcamWindow? Window { get; set; }

        public List<PciRoute> Routes { get; set; } = new List<PciRoute>();

        /// <summary>The match keys, one a line. The path comes last: Device knows by it a device it has already.</summary>
        public string Keys()
        {
            var keys = Window == null ? string.Empty : "bus:pci-host\n";
            foreach (var id in Ids)
                keys += "acpi:" + id + "\n";
            if (Uid != null)
                keys += "acpi-uid:" + Uid + "\n";
            return keys + "acpi-path:" + Path;
        }
    }
}
