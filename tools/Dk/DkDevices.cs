using System.Globalization;

namespace DotOS.Tools.Dk;

/// <summary>One device of <c>dk run --devices</c> (#199): its name and, for a disk, the file with its contents.</summary>
public sealed record DkDevice(string Name, string? File);

/// <summary>The devices that <c>dk run</c> knows, and QEMU's arguments for them. Each is there on every architecture.</summary>
public static class DkDevices
{
    private const string UsbBus = "dkusb.0";
    private const int AhciPorts = 6;
    private static readonly string[] Disks = ["nvme", "sata", "virtio-blk", "usb-disk"];
    private static readonly string[] Others = ["virtio-net", "e1000e", "usb-net", "usb-kbd", "usb-mouse", "usb-hub", "edu"];

    /// <summary>For a person who gave a name that is not among them.</summary>
    public static string Known => string.Join(", ", Disks.Select(name => name + "[=FILE]").Concat(Others));

    public static bool TryParse(string list, out IReadOnlyList<DkDevice> devices, out string error)
    {
        var found = new List<DkDevice>();
        devices = found;
        error = "";
        foreach (var each in list.Split(','))
        {
            var parts = each.Split('=', 2);
            var isDisk = Disks.Contains(parts[0]);
            if (!isDisk && !Others.Contains(parts[0]))
                error = $"there is no device '{each}'; these there are: {Known}";
            else if (!isDisk && parts.Length == 2)
                error = $"'{parts[0]}' takes no file";
            else if (parts is [_, ""])
                error = $"'{each}' needs a file after the =";
            else if (!isDisk && found.Any(device => device.Name == parts[0]))
                error = $"'{parts[0]}' is there twice: only disks can be";
            else if (isDisk && parts[0] == "sata" && found.Count(device => device.Name == "sata") == AhciPorts)
                error = $"there is room for {AhciPorts} sata disks";
            if (error.Length != 0)
                return false;
            found.Add(new DkDevice(parts[0], parts.Length == 2 ? parts[1] : null));
        }

        return true;
    }

    /// <summary>QEMU's arguments. A controller comes with the first device that needs it. Files are full paths without commas.</summary>
    public static IReadOnlyList<string> Arguments(IReadOnlyList<DkDevice> devices, bool hasIommu)
    {
        List<string> arguments = [];
        // QEMU's virtio devices go past an IOMMU unless they are told not to.
        var virtio = hasIommu ? ",iommu_platform=on" : "";
        var sata = 0;
        if (devices.Any(device => device.Name == "sata"))
            Device("ahci,id=dkahci");
        // Ports for each of them, whatever its speed.
        if (devices.Any(device => device.Name.StartsWith("usb-", StringComparison.Ordinal)))
            Device("qemu-xhci,id=dkusb,p2=8,p3=8");
        for (var i = 0; i < devices.Count; i++)
        {
            var (name, file) = devices[i];
            var id = "dk" + i.ToString(CultureInfo.InvariantCulture);
            if (Disks.Contains(name))
                arguments.AddRange(["-drive", $"if=none,id={id},{(file != null ? "format=raw,file=" + file : "driver=null-co,size=64M,read-zeroes=on,snapshot=on")}"]);
            else if (name.EndsWith("-net", StringComparison.Ordinal) || name == "e1000e")
                arguments.AddRange(["-netdev", "user,id=" + id]);
            Device(name switch
            {
                "nvme" => $"nvme,drive={id},serial={id}",
                "sata" => $"ide-hd,bus=dkahci.{(sata++).ToString(CultureInfo.InvariantCulture)},drive={id}",
                "virtio-blk" => $"virtio-blk-pci,drive={id},disable-legacy=on{virtio}",
                "usb-disk" => $"usb-storage,bus={UsbBus},drive={id}",
                "virtio-net" => $"virtio-net-pci-non-transitional,netdev={id}{virtio}",
                "e1000e" => $"e1000e,netdev={id}",
                "usb-net" => $"usb-net,bus={UsbBus},netdev={id}",
                "edu" => "edu,dma_mask=0xffffffffffffffff",
                _ => $"{name},bus={UsbBus}",
            });
        }

        return arguments;

        void Device(string device) => arguments.AddRange(["-device", device]);
    }
}
