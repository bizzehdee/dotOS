using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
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

        /// <summary>Bus (source): starts a node with its match keys, one per line (<c>pci:1234:11e8</c>…), under <paramref name="parent"/> (0: none).</summary>
        [IpcMethod(1)]
        Status BeginNode(string matchKeys, ulong parent, out ulong node);

        /// <summary>Bus: one of the node's resources, the <paramref name="index"/>th of its kind.</summary>
        [IpcMethod(2)]
        Status AddResource(ulong node, Capability resource, ResourceKind kind, byte index);

        /// <summary>Bus: the node is complete; Device binds it to a driver if one matches, on its own thread.</summary>
        [IpcMethod(3)]
        Status CommitNode(ulong node);

        /// <summary>Bus: the node is gone; its driver is told and every capability granted for it revoked.</summary>
        [IpcMethod(4)]
        Status RemoveNode(ulong node);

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

        /// <summary>Admin: unloads the driver, then loads it again and adds back the same devices.</summary>
        [IpcMethod(8)]
        Status Reload(string driver);

        /// <summary>Driver: publishes <paramref name="endpoint"/> as device <paramref name="device"/>'s, for clients' sessions.</summary>
        [IpcMethod(9)]
        Status Publish(ulong device, Endpoint endpoint);

        /// <summary>
        /// Any client: a session to the published device named <paramref name="name"/> (<c>&lt;driver&gt;.&lt;n&gt;</c>), a
        /// capability badged for this session alone; <see cref="Status.WouldBlock"/> until the driver has published it.
        /// </summary>
        [IpcMethod(10)]
        Status OpenSession(string name, out Endpoint session);

        /// <summary>
        /// Init only, once: the archive of driver packages (the initrd), moved to Device, which indexes every package signed by
        /// the trusted key in it (<c>keys/build.pub</c>), of this ABI and architecture.
        /// </summary>
        [IpcMethod(11)]
        Status UsePackages(MemoryObject packages);
    }

    /// <summary>What Device calls on a driver instance (#51): served by <c>DotKernel.Drivers.DriverHost</c>.</summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IDriverControl
    {
        public const ushort Protocol = 0x0009;

        /// <summary>Once per instance, before any device.</summary>
        [IpcMethod(1)]
        Status Start();

        /// <summary>One of device <paramref name="device"/>'s resources, before <see cref="AddDevice"/>.</summary>
        [IpcMethod(2)]
        Status GiveResource(ulong device, Capability resource, ResourceKind kind, byte index);

        /// <summary>Device <paramref name="device"/>, matched by <paramref name="matchKey"/>, has every resource it will get.</summary>
        [IpcMethod(3)]
        Status AddDevice(ulong device, string matchKey);

        /// <summary>The device is going: quiesce it, end its sessions; its capabilities are revoked afterwards.</summary>
        [IpcMethod(4)]
        Status RemoveDevice(ulong device);

        /// <summary>The instance is going: everything quiesced.</summary>
        [IpcMethod(5)]
        Status Stop();

        [IpcMethod(6)]
        Status Suspend();
    }
}
