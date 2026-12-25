using System;

namespace DotKernel.Drivers
{
    /// <summary>What a driver is (plan §8): a bus driver reports child devices, a device driver serves one of a subsystem's device interfaces, a filesystem driver serves volumes.</summary>
    public enum DriverKind
    {
        Device = 0,
        Bus = 1,
        FileSystem = 2,
    }

    /// <summary>How many instances run (plan §8.0): one for every matching device (the default), or one per device where isolating devices matters more than memory.</summary>
    public enum DriverInstances
    {
        Shared = 0,
        PerDevice = 1,
    }

    /// <summary>The kinds of hardware access a driver may ever be granted (plan §8.1 <c>capabilities</c>).</summary>
    [Flags]
    public enum DriverResources
    {
        None = 0,
        Mmio = 1,
        Irq = 2,
        Dma = 4,
        IoPorts = 8,

        /// <summary>What the firmware's code says of the device (#67, <see cref="DeviceContext.FirmwareObjects"/>).</summary>
        Firmware = 16,
    }

    /// <summary>
    /// Marks a driver's class (#50, plan §8): its package name (1-64 of a-z, 0-9 and '-'), version (major.minor.patch),
    /// kind and instancing. Exactly one class of a Driver-kind project carries it. Read at build time only, by dk-manifest.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class DriverAttribute : Attribute
    {
        public DriverAttribute(string name) => Name = name;

        public string Name { get; }

        public string Version { get; set; } = "1.0.0";

        public DriverKind Kind { get; set; } = DriverKind.Device;

        public DriverInstances Instances { get; set; } = DriverInstances.Shared;
    }

    /// <summary>A device interface the driver serves (the manifest's <c>interfaces</c>), such as an <c>IBlockDevice</c>.</summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class ProvidesAttribute : Attribute
    {
        public ProvidesAttribute(Type contract) => Contract = contract;

        public Type Contract { get; }
    }

    /// <summary>Copies the driver into each architecture's initrd, for devices needed before the disk (plan §2 boot).</summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class BootStartAttribute : Attribute
    {
    }

    /// <summary>A setting's type (#60).</summary>
    public enum SettingKind
    {
        Int,
        Bool,
        String,
    }

    /// <summary>
    /// A setting the driver reads from its Config section (#60): the manifest line <c>config.&lt;key&gt; = &lt;type&gt;
    /// &lt;default&gt;</c>. The owner may override it; the driver hears of changes through <c>IConfig.Watch</c>.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class SettingAttribute : Attribute
    {
        public SettingAttribute(string key, SettingKind kind, string defaultValue)
        {
            Key = key;
            Kind = kind;
            DefaultValue = defaultValue;
        }

        public string Key { get; }

        public SettingKind Kind { get; }

        public string DefaultValue { get; }
    }

    /// <summary>The subsystems a driver feeds (#55), each given to it as a capability with its devices.</summary>
    [Flags]
    public enum DriverFeeds
    {
        None = 0,

        /// <summary>A source of Input (keyboards, pointers).</summary>
        Input = 1,

        /// <summary>A source of Time (clocks).</summary>
        Time = 2,

        /// <summary>Console's admin: it attaches its own output device (UARTs).</summary>
        Console = 4,
    }

    /// <summary>The subsystems the driver feeds (the manifest's <c>feeds</c>, #55): what Device gives it besides hardware.</summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class FeedsAttribute : Attribute
    {
        public FeedsAttribute(DriverFeeds feeds) => Feeds = feeds;

        public DriverFeeds Feeds { get; }
    }

    /// <summary>The most hardware access the driver may ever be granted (the manifest's <c>capabilities</c>).</summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class RequiresAttribute : Attribute
    {
        public RequiresAttribute(DriverResources resources) => Resources = resources;

        public DriverResources Resources { get; }
    }

    /// <summary>Matches a PCI function by vendor and device id: <c>pci:vvvv:dddd</c>.</summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class MatchPciAttribute : Attribute
    {
        public MatchPciAttribute(ushort vendor, ushort device)
        {
            Vendor = vendor;
            Device = device;
        }

        public ushort Vendor { get; }

        public ushort Device { get; }
    }

    /// <summary>Matches a PCI function by class code: <c>pci-class:cc:ss:pp</c>.</summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class MatchPciClassAttribute : Attribute
    {
        public MatchPciClassAttribute(byte classCode, byte subclass, byte programmingInterface)
        {
            ClassCode = classCode;
            Subclass = subclass;
            ProgrammingInterface = programmingInterface;
        }

        public byte ClassCode { get; }

        public byte Subclass { get; }

        public byte ProgrammingInterface { get; }
    }

    /// <summary>Matches a USB device by vendor and product id: <c>usb:vvvv:pppp</c>.</summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class MatchUsbAttribute : Attribute
    {
        public MatchUsbAttribute(ushort vendor, ushort product)
        {
            Vendor = vendor;
            Product = product;
        }

        public ushort Vendor { get; }

        public ushort Product { get; }
    }

    /// <summary>Matches a USB interface by class: <c>usb-class:cc:ss:pp</c>.</summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class MatchUsbClassAttribute : Attribute
    {
        public MatchUsbClassAttribute(byte classCode, byte subclass, byte protocol)
        {
            ClassCode = classCode;
            Subclass = subclass;
            Protocol = protocol;
        }

        public byte ClassCode { get; }

        public byte Subclass { get; }

        public byte Protocol { get; }
    }

    /// <summary>Matches an ACPI device by hardware or compatible id: <c>acpi:PNP0303</c>.</summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class MatchAcpiAttribute : Attribute
    {
        public MatchAcpiAttribute(string id) => Id = id;

        public string Id { get; }
    }

    /// <summary>Matches a device-tree node by a string of its <c>compatible</c> list: <c>dt:arm,pl011</c>.</summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class MatchDeviceTreeAttribute : Attribute
    {
        public MatchDeviceTreeAttribute(string compatible) => Compatible = compatible;

        public string Compatible { get; }
    }

    /// <summary>
    /// Matches a node Device or a bus driver makes for a bus rather than a device (#52): <c>bus:platform-dt</c>,
    /// <c>bus:platform-dt</c>, <c>bus:pci-host</c>. The name is 1-32 of a-z, 0-9 and '-'.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class MatchBusAttribute : Attribute
    {
        public MatchBusAttribute(string name) => Name = name;

        public string Name { get; }
    }

    /// <summary>A filesystem driver's format, matched against volumes by the FileSystem subsystem: <c>fs:fat32</c>.</summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class MatchFileSystemAttribute : Attribute
    {
        public MatchFileSystemAttribute(string format) => Format = format;

        public string Format { get; }
    }

    /// <summary>
    /// The partition type of the volumes a filesystem driver takes (#75), for a format that the FileSystem subsystem does not recognise
    /// itself: <c>fs-type:0fc63daf-8483-4772-8e79-3d69d8477de4</c> with a GPT, <c>fs-type:83</c> with an MBR; in lower case.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class MatchVolumeTypeAttribute : Attribute
    {
        public MatchVolumeTypeAttribute(string type) => Type = type;

        public string Type { get; }
    }
}
