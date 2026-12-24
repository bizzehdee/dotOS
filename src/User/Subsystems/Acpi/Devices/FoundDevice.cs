#nullable enable
using System.Collections.Generic;
using DotKernel.AcpiSubsystem.Aml;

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

        /// <summary>What Device knows it by.</summary>
        public string Name => "acpi-path:" + Path;

        /// <summary>Null for one that is not in the namespace.</summary>
        public AmlNode? Node { get; set; }

        /// <summary>A key of its own that comes before its ids; empty for most.</summary>
        public string Bus { get; set; } = string.Empty;

        public List<string> Ids { get; }

        public string? Uid { get; }

        public Resources Resources { get; }

        /// <summary>A PCI host bridge's configuration space, for its own buses only; null for any other device.</summary>
        public EcamWindow? Window { get; set; }

        public List<PciRoute> Routes { get; set; } = new List<PciRoute>();

        /// <summary>The match keys, one a line. The path comes last: Device knows by it a device it has already.</summary>
        public string Keys()
        {
            var keys = Window != null ? "bus:pci-host\n" : Bus.Length != 0 ? "bus:" + Bus + "\n" : string.Empty;
            foreach (var id in Ids)
                keys += "acpi:" + id + "\n";
            if (Uid != null)
                keys += "acpi-uid:" + Uid + "\n";
            return keys + Name;
        }
    }
}
