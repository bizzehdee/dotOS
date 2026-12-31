using System;
using DotOS.Abi;
using DotOS.Hardware;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Drivers
{
    /// <summary>
    /// One device given to a driver (#51): the resources Device granted for it, by kind and index, and how to publish its
    /// endpoint. Each resource can be taken once; the block, Irq or buffer made from it owns the capability.
    /// </summary>
    public sealed class DeviceContext
    {
        private const int MaxResources = 16;

        private readonly ulong[] _handles = new ulong[MaxResources];
        private readonly ResourceKind[] _kinds = new ResourceKind[MaxResources];
        private readonly byte[] _indexes = new byte[MaxResources];
        private readonly ulong[] _a = new ulong[MaxResources];
        private readonly ulong[] _b = new ulong[MaxResources];
        private readonly DeviceManagerProxy _manager;

        // #57: what removal must reach before the driver hears of it: the interrupts handed out and the endpoints published.
        private const int MaxTracked = 16;
        private readonly Irq[] _irqs = new Irq[MaxTracked];
        private readonly Endpoint[] _published = new Endpoint[MaxTracked];
        private int _irqCount;
        private int _publishedCount;
        private Lock _trackLock;
        private const int MostWaits = 100;
        private const ulong WaitMilliseconds = 10;

        private PciConfig _configuration;
        private int _count;

        internal DeviceContext(ulong id, DeviceManagerProxy manager)
        {
            Id = id;
            _manager = manager;
        }

        /// <summary>Device's number for it, unique while the instance runs.</summary>
        public ulong Id { get; }

        /// <summary>The match key that chose this driver for it (<c>pci:1234:11e8</c>…).</summary>
        public string MatchKey { get; internal set; } = string.Empty;

        /// <summary>
        /// The <paramref name="index"/>th MMIO region (a BAR, a reg range), mapped uncached, or write-combining for memory
        /// such as a framebuffer (#55).
        /// </summary>
        public Status MapRegisters(int index, out RegisterBlock block, bool writeCombining = false)
        {
            block = null;
            var handle = Take(ResourceKind.Mmio, index);
            if (handle == 0)
                return Status.NotFound;
            var status = MmioRegisterBlock.Map(new MmioRegion(handle), out var mapped, writeCombining);
            block = mapped;
            return status;
        }

        /// <summary>
        /// The <paramref name="index"/>th MMIO region itself, not mapped, for a driver that lends it on (#94): Device lets only those of displays do that.
        /// </summary>
        public Status TakeRegion(int index, out Capability region)
        {
            region = new Capability(Take(ResourceKind.Mmio, index));
            return region.IsValid ? Status.Ok : Status.NotFound;
        }

        /// <summary>
        /// The memory BAR <paramref name="bar"/> of the function whose configuration space is <paramref name="config"/>, mapped (#70).
        /// Memory resources are numbered in BAR order, not by BAR, so it is found by its address. Once, as every resource.
        /// </summary>
        public Status MapBar(PciConfig config, int bar, out RegisterBlock block)
        {
            block = null;
            if (!config.TryGetBar(bar, out var decoded) || decoded.IsIo)
                return Status.NotFound;
            for (var i = 0; i < _count; i++)
            {
                if (_kinds[i] == ResourceKind.Mmio && _a[i] == decoded.Address)
                    return MapRegisters(_indexes[i], out block);
            }

            return Status.NotFound;
        }

        /// <summary>The <paramref name="index"/>th I/O port range (x86), opened.</summary>
        public Status OpenPorts(int index, out RegisterBlock block)
        {
            block = null;
            var handle = Take(ResourceKind.IoPorts, index);
            if (handle == 0)
                return Status.NotFound;
            var status = PortRegisterBlock.Open(new IoPortRange(handle), out var opened);
            block = opened;
            return status;
        }

        /// <summary>The PCI function's configuration space, mapped.</summary>
        public Status Configuration(out PciConfig config)
        {
            config = null;
            var handle = Take(ResourceKind.PciConfig, 0);
            if (handle == 0)
                return Status.NotFound;
            var status = MmioRegisterBlock.Map(new MmioRegion(handle), out var space);
            if (status != Status.Ok)
                return status;
            _configuration = config = new PciConfig(space);
            // The firmware can leave a function off, and so can a driver that was killed.
            config.TurnOn();
            return status;
        }

        internal void SaveConfiguration() => _configuration?.Save();

        // A card that was without power can take a second until it answers (PCI Express base specification, §6.6.1).
        internal void RestoreConfiguration()
        {
            for (var i = 0; i < MostWaits && _configuration != null && _configuration.IsGone; i++)
                Thread.Sleep(WaitMilliseconds);
            _configuration?.Restore();
        }

        // Called while the driver works with the device: this only reads (IDriverControl.HasDevice).
        internal bool HasDevice()
        {
            // Without the page, or with one that the driver closed, somebody else can look.
            if (_configuration == null || _configuration.Space.IsGone)
                return true;
            var addresses = new ulong[MaxResources];
            var count = 0;
            for (var i = 0; i < _count; i++)
            {
                if (_kinds[i] == ResourceKind.Mmio)
                    addresses[count++] = _a[i];
            }

            return _configuration.IsStillAt(addresses.AsSpan(0, count));
        }

        /// <summary>
        /// The <paramref name="index"/>th wired interrupt line. A PCI function's (#65) is shared: the driver clears
        /// <see cref="PciCommand.InterruptDisable"/> to use it, asks its device whether it interrupted, and acknowledges either
        /// way, since the line waits for everyone on it.
        /// </summary>
        public Status LineInterrupt(int index, out Irq irq)
        {
            irq = null;
            var handle = Take(ResourceKind.Irq, index);
            return handle == 0 ? Status.NotFound : Track(Irq.FromLine(new IrqHandler(handle), out irq), irq);
        }

        /// <summary>
        /// The same, arriving as <paramref name="bits"/> of the driver's own <paramref name="notification"/> (#132), so that one thread can wait for
        /// something else too; it is not to be waited for by itself.
        /// </summary>
        public Status LineInterrupt(int index, Notification notification, ulong bits, out Irq irq)
        {
            irq = null;
            var handle = Take(ResourceKind.Irq, index);
            return handle == 0 ? Status.NotFound : Irq.FromLine(new IrqHandler(handle), notification, bits, out irq);
        }

        /// <summary>A new MSI for the device, through its grant; <see cref="Status.NotImplemented"/> where there are none.</summary>
        public Status MessageInterrupt(out Irq irq)
        {
            irq = null;
            var grant = Peek(ResourceKind.Grant, 0);
            return grant == 0 ? Status.NotFound : Track(Irq.FromMsi(new DeviceGrant(grant), out irq), irq);
        }

        /// <summary>
        /// The same, arriving as <paramref name="bits"/> of the driver's own <paramref name="notification"/> (#72), so that one thread can
        /// wait for several devices; it is not to be waited for by itself.
        /// </summary>
        public Status MessageInterrupt(Notification notification, ulong bits, out Irq irq)
        {
            irq = null;
            var grant = Peek(ResourceKind.Grant, 0);
            return grant == 0 ? Status.NotFound : Irq.FromMsi(new DeviceGrant(grant), notification, bits, out irq);
        }

        /// <summary>DMA memory for the device, counted against its grant.</summary>
        public Status AllocateDma(int bytes, out DmaBuffer buffer, bool below4GiB = false)
        {
            buffer = null;
            var grant = Peek(ResourceKind.Grant, 0);
            return grant == 0 ? Status.NotFound : DmaBuffer.Allocate(new DeviceGrant(grant), bytes, out buffer, below4GiB);
        }

        /// <summary>
        /// Publishes <paramref name="endpoint"/>, which the driver serves, as the device's: Device gets a copy that can only
        /// send and be badged, and badges one per client session, so the driver can tell its clients apart
        /// (<c>IpcServer.CallerBadge</c>).
        /// </summary>
        public Status Publish(Endpoint endpoint)
        {
            var shared = endpoint.Duplicate(Rights.Send | Rights.Duplicate | Rights.Transfer, out var status);
            if (status == Status.Ok)
                status = _manager.Publish(Id, shared);
            if (status != Status.Ok)
                return status;
            _trackLock.Enter();
            if (_publishedCount < MaxTracked)
                _published[_publishedCount++] = endpoint;
            _trackLock.Exit();
            return Status.Ok;
        }

        /// <summary>
        /// Before <see cref="IDriver.RemoveDevice"/> (#57): every endpoint published for the device is shut, so its clients'
        /// calls, queued and later, return <see cref="Status.DeviceRemoved"/> (a request already received can still be
        /// answered), and every interrupt handed out for it is marked removed, so a thread waiting on one wakes with
        /// <see cref="Status.DeviceRemoved"/>. Shutting first keeps the reason when the driver then closes the endpoint.
        /// </summary>
        internal void BeginRemoval()
        {
            _trackLock.Enter();
            for (var i = 0; i < _publishedCount; i++)
                _published[i].Shut(Status.DeviceRemoved);
            for (var i = 0; i < _irqCount; i++)
                _irqs[i].MarkRemoved();
            _publishedCount = 0;
            _irqCount = 0;
            _trackLock.Exit();
        }

        private Status Track(Status status, Irq irq)
        {
            if (status != Status.Ok)
                return status;
            _trackLock.Enter();
            if (_irqCount < MaxTracked)
                _irqs[_irqCount++] = irq;
            _trackLock.Exit();
            return status;
        }

        /// <summary>
        /// What describes the <paramref name="index"/>th resource of <paramref name="kind"/> (#52): a physical base and length
        /// in bytes, a first port and count, or a bus range; false when there is none.
        /// </summary>
        public bool TryDescribe(ResourceKind kind, int index, out ulong a, out ulong b)
        {
            for (var i = 0; i < _count; i++)
            {
                if (_kinds[i] == kind && _indexes[i] == index)
                {
                    a = _a[i];
                    b = _b[i];
                    return true;
                }
            }

            a = b = 0;
            return false;
        }

        /// <summary>A bus driver's platform node (#52): a copy of the firmware tables Device gave it.</summary>
        public Status Firmware(out byte[] tables)
        {
            tables = null;
            var handle = Take(ResourceKind.Firmware, 0);
            if (handle == 0)
                return Status.NotFound;
            var memory = new MemoryObject(handle);
            tables = memory.ReadAll(out var status);
            memory.Close();
            return status;
        }

        /// <summary>
        /// A bus driver (#52): reports a child of this device, with its match keys; describe its resources on the builder,
        /// then commit it. Device carves and checks every resource.
        /// </summary>
        public Status ReportChild(string matchKeys, out ChildBuilder child)
        {
            var status = _manager.ReportChild(Id, matchKeys, out var id);
            child = status == Status.Ok ? new ChildBuilder(id, _manager) : null;
            return status;
        }

        /// <summary>
        /// What the firmware's code says of the device (#67), when the manifest's <c>capabilities</c> name it. It stays usable when the
        /// ACPI subsystem is restarted. Not to be called from <see cref="IDriver"/>'s own methods, which Device waits for.
        /// </summary>
        public Status FirmwareObjects(out AcpiDeviceProxy firmware)
        {
            var handle = Peek(ResourceKind.FirmwareObjects, 0);
            firmware = handle == 0 ? null : new AcpiDeviceProxy(new Endpoint(handle));
            return handle == 0 ? Status.NotFound : Status.Ok;
        }

        /// <summary>
        /// The volume that a filesystem driver is to serve (#75), which publishes an <see cref="IFileSystemDriver"/> for it. Reading what is
        /// on it can take longer than Device waits for <see cref="IDriver"/>'s methods: do that on a thread of its own, and publish then.
        /// </summary>
        public Status Volume(out BlockDeviceProxy volume)
        {
            var handle = Peek(ResourceKind.Volume, 0);
            volume = handle == 0 ? null : new BlockDeviceProxy(new Endpoint(handle));
            return handle == 0 ? Status.NotFound : Status.Ok;
        }

        /// <summary>The interface of a USB device that a class driver is to serve (#82). It has to be opened once, before anything else is asked of it.</summary>
        public Status UsbInterface(out UsbInterfaceProxy usb)
        {
            var handle = Peek(ResourceKind.UsbInterface, 0);
            usb = handle == 0 ? null : new UsbInterfaceProxy(new Endpoint(handle));
            return handle == 0 ? Status.NotFound : Status.Ok;
        }

        /// <summary>Input, as a source (#55): when the manifest's <c>feeds</c> names input.</summary>
        public Status Input(out InputProxy input)
        {
            var handle = Peek(ResourceKind.Service, 0);
            input = handle == 0 ? null : new InputProxy(new Endpoint(handle));
            return handle == 0 ? Status.NotFound : Status.Ok;
        }

        /// <summary>Time, as a source (#55): when the manifest's <c>feeds</c> names time.</summary>
        public Status Time(out TimeProxy time)
        {
            var handle = Peek(ResourceKind.Service, 1);
            time = handle == 0 ? null : new TimeProxy(new Endpoint(handle));
            return handle == 0 ? Status.NotFound : Status.Ok;
        }

        /// <summary>The driver's own Log writer (#60), recorded as <c>driver.&lt;name&gt;</c>.</summary>
        public Status Log(out LogProxy log)
        {
            var handle = Peek(ResourceKind.Service, 3);
            log = handle == 0 ? null : new LogProxy(new Endpoint(handle));
            return handle == 0 ? Status.NotFound : Status.Ok;
        }

        /// <summary>The driver's own Config section (#60), with the settings its <c>[Setting]</c> attributes declare.</summary>
        public Status Config(out ConfigProxy config)
        {
            var handle = Peek(ResourceKind.Service, 4);
            config = handle == 0 ? null : new ConfigProxy(new Endpoint(handle));
            return handle == 0 ? Status.NotFound : Status.Ok;
        }

        /// <summary>Console, as admin (#55): when the manifest's <c>feeds</c> names console.</summary>
        public Status Console(out ConsoleProxy console)
        {
            var handle = Peek(ResourceKind.Service, 2);
            console = handle == 0 ? null : new ConsoleProxy(new Endpoint(handle));
            return handle == 0 ? Status.NotFound : Status.Ok;
        }

        /// <summary>
        /// A child this bus driver reported (<see cref="ChildBuilder.Id"/>) is going (#57): it went by surprise, or it is
        /// being removed in order. Device removes its children first, tells its driver, then revokes what it had.
        /// </summary>
        public Status RemoveChild(ulong child, bool surprise) => _manager.RemoveNode(child, surprise);

        /// <summary>
        /// An <see cref="ISlotDriver"/>'s slot of this device (#72): something came or went in it, so Device asks the driver to look, or
        /// with <paramref name="eject"/> to empty it, once those who use what is in it have let go.
        /// </summary>
        public Status SlotEvent(uint bus, uint slot, bool eject) => _manager.SlotEvent(Id, bus, slot, eject);

        /// <summary>
        /// A PCI host bridge's driver, after it released the window (#66): the configuration space of one function behind it. Close
        /// it before reporting the function.
        /// </summary>
        public Status OpenConfiguration(uint requesterId, out MmioRegisterBlock page)
        {
            page = null;
            var status = _manager.OpenConfiguration(Id, requesterId, out var region);
            return status == Status.Ok ? MmioRegisterBlock.Map(new MmioRegion(region.Handle), out page) : status;
        }

        /// <summary>Gives back a resource the driver is done with (#52), after closing whatever it made from it.</summary>
        public Status Release(ResourceKind kind, int index) => _manager.ReleaseResource(Id, kind, (byte)index);

        internal bool Add(ulong handle, ResourceKind kind, byte index, ulong a, ulong b)
        {
            if (_count == MaxResources)
                return false;
            _handles[_count] = handle;
            _kinds[_count] = kind;
            _indexes[_count] = index;
            _a[_count] = a;
            _b[_count] = b;
            _count++;
            return true;
        }

        // The resource's handle, no longer the context's to give; 0 when there is none.
        /// <summary>
        /// After <see cref="IDriver.RemoveDevice"/>: closes every capability the context still holds, the ones the driver only
        /// looked at (#60: the grant, the subsystems it feeds, its Log writer and Config section, copies Device does not
        /// revoke). A driver instance has few capability slots, and each bind would otherwise use some for good.
        /// </summary>
        internal void CloseAll()
        {
            for (var i = 0; i < _count; i++)
            {
                if (_handles[i] != 0)
                    new Capability(_handles[i]).Close();
                _handles[i] = 0;
            }
        }

        private ulong Take(ResourceKind kind, int index)
        {
            for (var i = 0; i < _count; i++)
            {
                if (_kinds[i] == kind && _indexes[i] == index && _handles[i] != 0)
                {
                    var handle = _handles[i];
                    _handles[i] = 0;
                    return handle;
                }
            }

            return 0;
        }

        private ulong Peek(ResourceKind kind, int index)
        {
            for (var i = 0; i < _count; i++)
            {
                if (_kinds[i] == kind && _indexes[i] == index)
                    return _handles[i];
            }

            return 0;
        }
    }
}
