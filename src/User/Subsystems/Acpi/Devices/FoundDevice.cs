#nullable enable
using System.Collections.Generic;
using DotKernel.AcpiSubsystem.Aml;
using DotKernel.AcpiSubsystem.Events;

namespace DotKernel.AcpiSubsystem.Devices
{
    /// <summary>One device to report (#65).</summary>
    internal sealed class FoundDevice
    {
        // FNV-1a.
        private const ulong HashStart = 0xCBF2_9CE4_8422_2325;
        private const ulong HashFactor = 0x100_0000_01B3;

        public FoundDevice(string path, List<string> ids, string? uid, Resources resources)
        {
            Path = path;
            Ids = ids;
            Uid = uid;
            Resources = resources;
            Badge = HashStart;
            for (var i = 0; i < path.Length; i++)
                Badge = (Badge ^ path[i]) * HashFactor;
        }

        public string Path { get; }

        /// <summary>
        /// What marks its driver's handle (#67): made from its path alone, so that a handle means the same device after a restart of
        /// this subsystem.
        /// </summary>
        public ulong Badge { get; }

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

        /// <summary>Whether the firmware handed the hot-plug slots behind this host bridge over (#72).</summary>
        public bool HasNativeHotPlug { get; set; }

        public List<PciRoute> Routes { get; set; } = new List<PciRoute>();

        /// <summary>The methods behind an event device's interrupts (#69); null for any other device.</summary>
        public EventDevice? Events { get; set; }

        /// <summary>The device a handle is for; null when none is, or two would be, as a handle must never reach another device.</summary>
        public static FoundDevice? WithBadge(List<FoundDevice> found, ulong badge)
        {
            FoundDevice? match = null;
            foreach (var device in found)
            {
                if (device.Badge != badge)
                    continue;
                if (match != null)
                    return null;
                match = device;
            }

            return match;
        }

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
