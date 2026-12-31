using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Interfaces
{
    /// <summary>What a device node's resource capability is (#51).</summary>
    public enum ResourceKind : byte
    {
        None = 0,

        /// <summary>An MmioRegion of the device's registers (a BAR, or a device-tree reg range).</summary>
        Mmio = 1,

        /// <summary>The MmioRegion of a PCI function's 4 KiB configuration space.</summary>
        PciConfig = 2,

        /// <summary>An IoPortRange (x86).</summary>
        IoPorts = 3,

        /// <summary>An IrqHandler for a wired interrupt line.</summary>
        Irq = 4,

        /// <summary>The device's DeviceGrant: its DMA memory and MSIs.</summary>
        Grant = 5,

        /// <summary>A read-only memory object with the firmware's tables: a platform node's (#52).</summary>
        Firmware = 6,

        /// <summary>
        /// A PCI host bridge's bus numbers (a = first, b = last; #52): a description Device checks its children's
        /// requester ids and configuration pages against, never a capability.
        /// </summary>
        BusRange = 7,

        /// <summary>
        /// A capability to a subsystem the driver feeds (#55): index 0 Input (a source), 1 Time (a source), 2 Console (admin);
        /// and its own (#60): 3 its Log writer, 4 its Config section.
        /// </summary>
        Service = 8,

        /// <summary>
        /// A PCI function's wired interrupt (#65): only asked for, by bus &lt;&lt; 8 | device &lt;&lt; 3 | pin (0 for INTA). Device
        /// gives an <see cref="Irq"/> for the line that the host bridge's routes name (<see cref="IDeviceManager.RouteInterrupt"/>).
        /// </summary>
        PciInterrupt = 9,

        /// <summary>
        /// What the firmware's own code says of the device (#67): an endpoint of the ACPI subsystem's, <see cref="IAcpiDevice"/>, for
        /// this device alone. The one kind a <see cref="ServiceRoles.Firmware"/> caller may add.
        /// </summary>
        FirmwareObjects = 10,

        /// <summary>
        /// The system itself deals with the hot-plug slots behind this PCI host bridge (#72), as the firmware handed them over or there
        /// is none that would: a description, never a capability. Without it the firmware says what comes and goes.
        /// </summary>
        NativeHotPlug = 11,

        /// <summary>
        /// A slot or port of its parent that the device sits in (#72), from the innermost: a bus &lt;&lt; 8 | slot, b 1 when the parent's
        /// driver can empty it for a user: a description, never a capability.
        /// </summary>
        Slot = 12,

        /// <summary>
        /// A session to a volume (#75), <see cref="IBlockDevice"/>, for its filesystem's driver. The one kind a
        /// <see cref="ServiceRoles.FileSystem"/> caller may add.
        /// </summary>
        Volume = 13,

        /// <summary>
        /// A session to an interface of a USB device (#82), <see cref="IUsbInterface"/>, for its class driver. Only a bus driver may add it, to a
        /// child that it is reporting.
        /// </summary>
        UsbInterface = 14,

        /// <summary>
        /// The address that the firmware has for a network card (#134): a the address, its first byte the lowest; b which device it is for, when it is
        /// one behind this. A description, never a capability, and only for bus drivers and those of network cards.
        /// </summary>
        NetworkAddress = 15,
    }

    /// <summary>
    /// The Device subsystem (#51, plan §8): bus drivers report device nodes and their resources; Device matches each node
    /// against the signed driver packages it indexed, loads each driver once, grants the running instance the node's
    /// resources and adds the device; drivers publish each device's endpoint; clients open sessions to it. Calls need the
    /// role their group names (<see cref="ServiceRoles"/>); drivers call with the badge Device gave their instance.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IDeviceManager
    {
        public const ushort Protocol = 0x0008;

        /// <summary>Init's badge: only Init may hand over the packages.</summary>
        public const ulong InitBadge = 1;

        /// <summary>What an eject signals (#66): nobody uses the device any more, or it could not be had back.</summary>
        public const ulong EjectedBit = 1;
        public const ulong NotEjectedBit = 2;

        /// <summary>What <see cref="WatchPublished"/> signals (#71).</summary>
        public const ulong PublishedChangedBit = 1;

        /// <summary>Bus (source): starts a node with its match keys, one per line (<c>pci:1234:11e8</c>…), under <paramref name="parent"/> (0: none).</summary>
        [IpcMethod(1)]
        Status BeginNode(string matchKeys, ulong parent, out ulong node);

        /// <summary>Bus, a bus driver for <see cref="ResourceKind.UsbInterface"/>, Firmware for <see cref="ResourceKind.FirmwareObjects"/> and FileSystem for <see cref="ResourceKind.Volume"/>: one of the node's resources, the <paramref name="index"/>th of its kind.</summary>
        [IpcMethod(2)]
        Status AddResource(ulong node, Capability resource, ResourceKind kind, byte index);

        /// <summary>Bus: the node is complete; Device binds it to a driver if one matches, on its own thread.</summary>
        [IpcMethod(3)]
        Status CommitNode(ulong node);

        /// <summary>
        /// Bus, for a node it reported (a source's own, a bus driver's child, or FileSystem's volume): the device is going (#57). Its children go
        /// first, deepest first; then its driver is told (<see cref="IDriverControl.RemoveDevice"/>), then every capability
        /// granted for it is revoked. <paramref name="surprise"/>: it has already gone, so the driver must not touch it.
        /// </summary>
        [IpcMethod(4)]
        Status RemoveNode(ulong node, bool surprise);

        /// <summary>
        /// Admin: the <paramref name="index"/>th indexed driver, its version, whether an instance runs, and how many devices
        /// it has; <see cref="Status.NotFound"/> past the last.
        /// </summary>
        [IpcMethod(5)]
        Status List(uint index, out string driver, out string version, out bool running, out uint devices);

        /// <summary>Admin: starts the driver's instance without a device.</summary>
        [IpcMethod(6)]
        Status Load(string driver);

        /// <summary>Admin: removes each of the driver's devices, stops it, revokes what it held and ends it.</summary>
        [IpcMethod(7)]
        Status Unload(string driver);

        /// <summary>Admin: unloads the driver, then loads it again and adds back the same devices. One that is not the initrd's is read from the disk again
        /// first (#80), also when nobody knew of it before; when it is not there or not whole, it stays the one that it was.</summary>
        [IpcMethod(8)]
        Status Reload(string driver);

        /// <summary>Driver: publishes <paramref name="endpoint"/> as device <paramref name="device"/>'s, for clients' sessions.</summary>
        [IpcMethod(9)]
        Status Publish(ulong device, Endpoint endpoint);

        /// <summary>
        /// Any client but Firmware: a session to the published device named <paramref name="name"/> (<c>&lt;driver&gt;.&lt;n&gt;</c>), a
        /// capability badged for this session alone; <see cref="Status.WouldBlock"/> until the driver has published it.
        /// </summary>
        [IpcMethod(10)]
        Status OpenSession(string name, out Endpoint session);

        /// <summary>
        /// Init only, once: the archive of driver packages (the initrd), moved to Device, which indexes every package signed by
        /// the trusted key in it (<c>dotos-build.pub</c>), of this ABI and architecture.
        /// </summary>
        [IpcMethod(11)]
        Status UsePackages(MemoryObject packages);

        /// <summary>
        /// Init only (#52): Device starts the platform's nodes: the boot framebuffer, the boot clock and, on a machine without ACPI
        /// tables, the root node <c>bus:platform-dt</c> with the kernel's copy of the device tree, for the platform driver. With
        /// ACPI the ACPI subsystem reports the devices (#65).
        /// </summary>
        [IpcMethod(12)]
        Status StartPlatform();

        /// <summary>
        /// A bus driver (#52): a child of its device <paramref name="parent"/>, with its match keys one per line; Device carves
        /// each resource it then describes. Firmware (#65): a device under no other (0), whose last key names it for good;
        /// <see cref="Status.AlreadyExists"/> when Device has it. FileSystem (#75): the same for a volume, whose keys are those of a
        /// filesystem driver and last <c>volume:&lt;name&gt;</c>.
        /// </summary>
        [IpcMethod(13)]
        Status ReportChild(ulong parent, string matchKeys, out ulong child);

        /// <summary>
        /// A bus driver: one of the child's resources, which Device checks and carves from the hardware root: Mmio and
        /// PciConfig (a base, b bytes), IoPorts (a first, b count), Irq (a line, b 1 for level, c 1 for active-low, 2 for
        /// shared), Grant (a requester id, b DMA pages, c MSIs), BusRange (a first, b last; a description only), NativeHotPlug, Slot and NetworkAddress (descriptions only) or PciInterrupt (a
        /// which pin; <see cref="Status.NotFound"/> when the host bridge has no route for it). Under a host bridge a line is only
        /// had through its routes.
        /// </summary>
        [IpcMethod(14)]
        Status DescribeResource(ulong child, ResourceKind kind, ulong a, ulong b, ulong c, byte index);

        /// <summary>A bus driver: the child is complete and is bound to its driver.</summary>
        [IpcMethod(15)]
        Status CommitChild(ulong child);

        /// <summary>
        /// A driver: it is done with one of its device's resources, which Device revokes and gives back (#52: Pci gives
        /// back its ECAM window once it has enumerated, so its children's configuration pages can be carved).
        /// </summary>
        [IpcMethod(16)]
        Status ReleaseResource(ulong device, ResourceKind kind, byte index);

        /// <summary>
        /// Init only (#55): Device's capabilities to Input and Time (as a source) and Console (as admin), children of which
        /// go to each driver whose manifest says it feeds them.
        /// </summary>
        [IpcMethod(17)]
        Status UseServices(Endpoint input, Endpoint time, Endpoint console);

        /// <summary>
        /// Init only (#58): a subsystem drivers feed was restarted and lost what they gave it, so every running driver whose
        /// manifest feeds one of <paramref name="feeds"/> (the SDK's <c>DriverFeeds</c> bits: 1 Input, 2 Time, 4 Console)
        /// is reloaded and feeds it again.
        /// </summary>
        [IpcMethod(18)]
        Status Refeed(uint feeds);

        /// <summary>
        /// Admin (#149): the <paramref name="index"/>th device node: its parent (0: none), its first match key, the driver bound to
        /// it and the name it is published under (each empty without one); <see cref="Status.NotFound"/> past the last. Nodes
        /// come and go, so a walk can miss one or see one twice.
        /// </summary>
        [IpcMethod(19)]
        Status NodeAt(uint index, out ulong node, out ulong parent, out string matchKey, out string driver, out string name);

        /// <summary>
        /// Admin (#149): ends the driver's running instance as a crash would, so Device restarts it and binds its devices
        /// again; <see cref="Status.InvalidArgument"/> when none runs.
        /// </summary>
        [IpcMethod(20)]
        Status Kill(string driver);

        /// <summary>
        /// Firmware (#65), for a host bridge it is describing: the interrupt pin <paramref name="source"/> (as for
        /// <see cref="ResourceKind.PciInterrupt"/>) arrives at <paramref name="line"/>.
        /// </summary>
        [IpcMethod(21)]
        Status RouteInterrupt(ulong node, uint source, uint line, bool level, bool activeLow);

        /// <summary>
        /// Firmware (#66): its device <paramref name="name"/> (its last key) has notified <paramref name="value"/>, which goes to the
        /// driver. <see cref="Status.NotFound"/> when Device does not have it; without a driver it is dropped.
        /// </summary>
        [IpcMethod(22)]
        Status NotifyDevice(string name, uint value);

        /// <summary>Firmware (#66): something came or went in a slot of its PCI host bridge <paramref name="bridge"/>, whose driver looks.</summary>
        [IpcMethod(23)]
        Status CheckSlot(string bridge, uint bus, uint slot);

        /// <summary>
        /// Firmware (#66): what is in the slot is to be ejected. Its drivers are told and lose it; then <paramref name="done"/> gets
        /// <see cref="EjectedBit"/> or <see cref="NotEjectedBit"/>.
        /// </summary>
        [IpcMethod(24)]
        Status EjectSlot(string bridge, uint bus, uint slot, Notification done);

        /// <summary>Firmware (#66): the same for a device it reported itself; <paramref name="surprise"/> when it has gone already.</summary>
        [IpcMethod(25)]
        Status EjectDevice(string name, bool surprise, Notification done);

        /// <summary>
        /// A PCI host bridge's driver (#66), once it gave the window back: the configuration page of one function on its buses, also
        /// while a child of the bridge has it. It is to be closed before the function is reported.
        /// </summary>
        [IpcMethod(26)]
        Status OpenConfiguration(ulong device, uint requesterId, out Capability page);

        /// <summary>
        /// Storage (#71), of the block devices, FileSystem (#75), of the volumes its drivers have ready, and Network (#86), of the cards: the one, for
        /// <see cref="OpenSession"/>, that was published first after <paramref name="after"/> (0 to begin), and which
        /// <paramref name="node"/> it is. Each publication has a greater number than any before, also across Device's own restarts; so one
        /// whose driver was restarted can be told from the one before, and a walk never misses one that stays. <paramref name="isLeaving"/>
        /// (#72): it is to be taken out, which waits for <see cref="ReleaseBlockDevice"/>. <see cref="Status.NotFound"/> past the last.
        /// </summary>
        [IpcMethod(27)]
        Status NextPublished(ulong after, out string name, out ulong publication, out ulong node, out bool isLeaving);

        /// <summary>
        /// The same three: bit 1 of <paramref name="changed"/>, instead of any earlier one from that role, is signalled whenever one of these is
        /// published or goes, and at once.
        /// </summary>
        [IpcMethod(28)]
        Status WatchPublished(Notification changed);

        /// <summary>
        /// Storage (#72), about a device that is leaving: nothing of it is unwritten and nobody uses it (<see cref="Status.Ok"/>), or it has
        /// to stay for the reason <paramref name="status"/>, and then everything in its slot does.
        /// </summary>
        [IpcMethod(29)]
        Status ReleaseBlockDevice(ulong publication, Status status);

        /// <summary>
        /// Admin (#72): the slot or port with the published device <paramref name="name"/> is to be emptied, with everything in it. Storage
        /// lets go of its disks first; then <paramref name="done"/> gets <see cref="EjectedBit"/>, or <see cref="NotEjectedBit"/> when it
        /// stays. <see cref="Status.NotImplemented"/> when the device cannot be taken out while the system runs.
        /// </summary>
        [IpcMethod(30)]
        Status Eject(string name, Notification done);

        /// <summary>
        /// A driver (#72), for a slot of its own <paramref name="device"/>: something came or went, so it is asked to look
        /// (<see cref="IDriverControl.CheckSlot"/>) behind the removals under way; or, with <paramref name="eject"/>, somebody at the
        /// machine wants it emptied, and <see cref="IDriverControl.EjectEnded"/> says how that went.
        /// </summary>
        [IpcMethod(31)]
        Status SlotEvent(ulong device, uint bus, uint slot, bool eject);

        /// <summary>
        /// FileSystem (#75), when it starts or stops: every volume that was reported through this badge goes, its driver finishing with it
        /// first; then <paramref name="done"/> gets <see cref="EjectedBit"/>.
        /// </summary>
        [IpcMethod(32)]
        Status RemoveAll(Notification done);

        /// <summary>
        /// Whether <paramref name="node"/> is one the caller reported and that is still here: <see cref="Status.NotFound"/> when it was removed,
        /// or was an earlier Device's (#161). No two Devices give the same number.
        /// </summary>
        [IpcMethod(33)]
        Status HasNode(ulong node);

        /// <summary>The largest driver from the disk, as the archive that it is there.</summary>
        public const int MaxDriverBytes = 8 * 1024 * 1024;

        /// <summary>
        /// Package (#80, <see cref="ServiceRoles.DriverInstaller"/>): whether the driver <paramref name="name"/> in <paramref name="archive"/> could be
        /// used, before it is stored: a ustar archive with its package as in the initrd, moved to Device. After
        /// anything but Ok, <paramref name="problem"/> says why: <see cref="Status.AlreadyExists"/> when a newer version is installed, and it is not
        /// <paramref name="anyVersion"/>; <see cref="Status.WouldBlock"/> until the drivers that are installed have been read.
        /// </summary>
        [IpcMethod(34)]
        Status CheckDriver(string name, MemoryObject archive, bool anyVersion, out string problem);

        /// <summary>
        /// As <see cref="CheckDriver"/> for any version, once it is stored: from now on it is the driver of that name, and devices that waited for it get
        /// it. One that runs goes on in its old version until it is loaded again, at once with <paramref name="reload"/>.
        /// </summary>
        [IpcMethod(35)]
        Status UseDriver(string name, MemoryObject archive, bool reload, out string problem);

        /// <summary>
        /// Package (#92): the version of the driver <paramref name="name"/> that is installed, though an older one may still run. <see cref="Status.NotFound"/> without
        /// one, and <see cref="Status.WouldBlock"/> until those on the disk have been read.
        /// </summary>
        /// <param name="isPartOfSystem">From the initrd, so that it cannot be replaced.</param>
        [IpcMethod(36)]
        Status InstalledDriver(string name, out string version, out bool isPartOfSystem);

        /// <summary>
        /// Init, before the machine sleeps (#109): every driver leaves its devices alone, those below another's first. Then <paramref name="done"/> gets
        /// <see cref="EjectedBit"/>, or <see cref="NotEjectedBit"/> when one refused and all go on as before. Nothing else happens to any device until
        /// <see cref="ResumeDrivers"/>.
        /// </summary>
        [IpcMethod(37)]
        Status SuspendDrivers(Notification done);

        /// <summary>Init, after that: what the driver <paramref name="refusedBy"/> answered.</summary>
        [IpcMethod(38)]
        Status SuspendAnswer(out string refusedBy);

        /// <summary>
        /// Init, once the machine is awake or did not sleep: the drivers set their devices up again, and one that cannot is started anew. Also right for
        /// drivers that are still being suspended. <see cref="EjectedBit"/> tells when all are done.
        /// </summary>
        [IpcMethod(39)]
        Status ResumeDrivers(Notification done);
    }

    /// <summary>What Device calls on a driver instance (#51): served by <c>DotOS.Drivers.DriverHost</c>.</summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IDriverControl
    {
        public const ushort Protocol = 0x0009;

        /// <summary>Once per instance, before any device.</summary>
        [IpcMethod(1)]
        Status Start();

        /// <summary>
        /// One of device <paramref name="device"/>'s resources, before <see cref="AddDevice"/>, with what describes it: a
        /// physical base and length in bytes, a first port and count, or a bus range (#52: then no capability).
        /// </summary>
        [IpcMethod(2)]
        Status GiveResource(ulong device, Capability resource, ResourceKind kind, byte index, ulong a, ulong b);

        /// <summary>Device <paramref name="device"/>, matched by <paramref name="matchKey"/>, has every resource it will get.</summary>
        [IpcMethod(3)]
        Status AddDevice(ulong device, string matchKey);

        /// <summary>
        /// The device is going (#57): quiesce it, or with <paramref name="surprise"/> fail what is outstanding without touching
        /// it, and end its sessions; its capabilities are revoked afterwards.
        /// </summary>
        [IpcMethod(4)]
        Status RemoveDevice(ulong device, bool surprise);

        /// <summary>The instance is going: everything quiesced.</summary>
        [IpcMethod(5)]
        Status Stop();

        [IpcMethod(6)]
        Status Suspend();

        /// <summary>The firmware notified <paramref name="value"/> on the device (#66); <see cref="Status.NotImplemented"/> from a driver that takes none.</summary>
        [IpcMethod(7)]
        Status Notify(ulong device, uint value);

        /// <summary>
        /// The device is a PCI host bridge (#66): report what came in the slot and remove what went. <see cref="Status.WouldBlock"/>
        /// when it is to be asked again once the removals are done.
        /// </summary>
        [IpcMethod(8)]
        Status CheckSlot(ulong device, uint bus, uint slot);

        /// <summary>The same bridge (#66): remove everything in the slot, which is still there.</summary>
        [IpcMethod(9)]
        Status EjectSlot(ulong device, uint bus, uint slot);

        /// <summary>
        /// An ejection of the slot ended (#72): with <paramref name="isEmpty"/> nobody uses what is in it, so that it can lose its power;
        /// otherwise everything stays as it was.
        /// </summary>
        [IpcMethod(10)]
        Status EjectEnded(ulong device, uint bus, uint slot, bool isEmpty);

        /// <summary>
        /// Whether the PCI function is still the one that the driver was given (#159), asked before its slot is looked at: while the driver has its
        /// configuration page mapped, nobody else can read that. True too when the driver has not mapped it, or it is no PCI function.
        /// </summary>
        [IpcMethod(11)]
        Status HasDevice(ulong device, out bool isThere);

        /// <summary>
        /// The machine is awake after <see cref="Suspend"/>, or did not sleep (#109): every device is set up again under the sessions it has.
        /// <see cref="Status.NotImplemented"/> from a driver that has to be started anew instead.
        /// </summary>
        [IpcMethod(12)]
        Status Resume();
    }
}
