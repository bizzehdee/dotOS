using System;
using DotOS.Abi;
using DotOS.Drivers;
using DotOS.Hardware;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Processes;
using DotOS.User.Runtime;

namespace DotOS.DeviceSubsystem
{
    /// <summary>
    /// <see cref="IDeviceManager"/> (#51, plan §8.1). Bus drivers report nodes; a committed node goes to the worker thread,
    /// which binds it to the best indexed driver: the driver's one instance is started through Process if it is not
    /// running (control endpoint and a badged Device capability only), then given a child of each of the node's resources
    /// its manifest allows, then <c>AddDevice</c>. Every call into a driver runs on the worker, never on the IPC thread,
    /// because a driver calls back (Publish) while Device waits on it. Removing a node revokes what its driver was given.
    /// A driver whose process dies is restarted with back-off and gets its devices back with fresh capabilities.
    /// </summary>
    internal sealed partial class DeviceService : IDeviceManager
    {
        // A PC's firmware can name a hundred devices (#65), most of which no driver wants.
        private const int MaxNodes = 256;
        private const int MaxRoutes = 1024;
        private const int MaxInstances = 48;
        private const ulong ConfigurationBytes = 4096;      // of a PCI function
        private const uint MostChecks = 3;                  // of a slot, for one event

        // #57: an instance with no devices is stopped after IdleNanoseconds; the worker looks every IdleCheckNanoseconds.
        private const ulong IdleNanoseconds = 30_000_000_000;
        private const ulong IdleCheckNanoseconds = 1_000_000_000;

        // Every driver instance's quota (#55), carved from Process's: drivers are small, and a service-sized default for each
        // would use Process's CPU weight up after a few of them. 64 capabilities since #60, and 96 since virtio-console was seen with 58 (#215): each live device also holds its
        // driver's Log writer and Config section, and edu-driver's MSI, threads and mappings had used 32 up.
        private const ulong DriverMemoryBytes = 6UL * 1024 * 1024;       // the most that one was seen with is 3.6 (#215)
        private const ulong DriverThreads = 10;
        private const ulong DriverCapabilities = 96;
        private const ulong DriverCpuWeight = 16;

        // A driver of disks (#70), volumes (#75), buses or USB interfaces (#82): it has several, each with a thread, an endpoint, a Log writer and a Config section.
        private const ulong ManyDevicesMemoryBytes = 8UL * 1024 * 1024;
        private const ulong ManyDevicesThreads = 24;
        private const ulong ManyDevicesCapabilities = 192;

        // The driver of one volume (#76). It has objects of many sizes, and the heap has 256 KiB, and a capability, for each size there is.
        private const ulong VolumeDriverMemoryBytes = 16UL * 1024 * 1024;
        private const ulong VolumeDriverCapabilities = 128;

        // A driver whose clients hand it much memory (#181): 32 batches of 64 KiB to a network card's, 8 transfers of as much for each USB
        // interface. Its heap grows by 4 MiB before it is collected, and without room for more a call comes without its memory.
        private const ulong BufferDriverMemoryBytes = 16UL * 1024 * 1024;

        // One that carries bytes for somebody: virtio-console used 7.6 MiB for a package sent to it (#215).
        private const ulong StreamDriverMemoryBytes = 12UL * 1024 * 1024;

        // What is set aside for a driver (#257): the most that one of its kind used in the integration tests without much to carry.
        private const ulong DriverGuaranteed = 3UL * 1024 * 1024;
        private const ulong VolumeDriverGuaranteed = 6UL * 1024 * 1024;
        private const ulong BufferDriverGuaranteed = 5UL * 1024 * 1024;
        private const int MaxWork = MaxNodes + 64;       // every node can be waiting to be bound
        private const ulong StopWaitNanoseconds = 3_000_000_000;
        private const ulong DriverBadge = 1UL << 50;
        private const ulong InstanceMask = 0xFFFF;

        // More nodes than one Device ever makes.
        private const ulong NodesForOne = 1_000_000;
        private const ulong EndedBit = 1;
        private const ulong WorkBit = 1;
        private const ulong DoneBit = 1;
        private const ulong CallTimeoutNanoseconds = 10_000_000_000;

        // #72: how long Storage has to write a slot's disks out; less than the ACPI subsystem waits for an ejection.
        private const ulong ReleaseNanoseconds = 30_000_000_000;
        private const Rights EndpointRights = Rights.Send | Rights.Duplicate | Rights.Transfer;

        private static Lock s_lock;

        private DriverIndex _index = new DriverIndex();
        private bool _indexed;
        private readonly ProcessServiceProxy _process;
        private readonly Endpoint _self;
        private readonly HardwareRoot _root;
        private readonly LogProxy _log;          // Device's writer: driver delegator, reporter, auditor (#60)
        private readonly ConfigProxy _config;    // with the driver delegator's bit (#60)
        private readonly System.Collections.Generic.List<DriverOwn> _own = new System.Collections.Generic.List<DriverOwn>();
        private readonly Endpoint[] _services = new Endpoint[3];       // Input, Time, Console (#55)
        private readonly Node[] _nodes = new Node[MaxNodes];
        private readonly Instance[] _instances = new Instance[MaxInstances];
        private readonly Work[] _work = new Work[MaxWork];
        private readonly System.Collections.Generic.Dictionary<string, ProgramArchive> _archives = new System.Collections.Generic.Dictionary<string, ProgramArchive>();   // the worker's (#80)
        private readonly Endpoint _files;        // /System/Drivers, to read (#80)
        private DiskDrivers _disk;
        private readonly Notification _workReady;
        private int _workHead;
        private int _workCount;
        private ulong _nextNode;
        private ulong _nextInstance;
        private ulong _nextSession;
        private ulong _lastPublication;
        private Notification _blockWatcher;      // Storage's (#71)
        private Notification _volumeWatcher;     // FileSystem's (#75)
        private Notification _displayWatcher;    // Display's (#94)
        private Notification _netWatcher;        // Network's (#86)
        private Work _asked;                     // the ejection that Eject is about to queue, under the lock
        private readonly System.Collections.Generic.List<Work> _ejections = new System.Collections.Generic.List<Work>();   // the worker's

        /// <param name="before">How many Devices there were before this one: a node's number is never one of theirs (#161).</param>
        public DeviceService(ProcessServiceProxy process, Endpoint self, Notification workReady, HardwareRoot root, ulong before, LogProxy log = null,
            ConfigProxy config = null, Endpoint files = default)
        {
            _files = files;
            _log = log;
            _config = config;
            _process = process;
            _root = root;
            _self = self;
            _workReady = workReady;
            _nextNode = before * NodesForOne;
            Thread.Start(Worker);
        }

        public Status BeginNode(string matchKeys, ulong parent, out ulong node)
        {
            node = 0;
            var owner = IpcServer.CallerBadge;
            if (!ServiceRoles.Has(owner, ServiceRoles.Source))
                return Status.MissingRights;
            var keys = SplitLines(matchKeys);
            if (keys.Length == 0)
                return Status.InvalidArgument;
            s_lock.Enter();
            var slot = Free(_nodes);
            if (slot >= 0)
            {
                node = ++_nextNode;
                _nodes[slot] = new Node(node, owner, keys, parent);
            }

            s_lock.Exit();
            return slot < 0 ? Status.QuotaExceeded : Status.Ok;
        }

        public Status AddResource(ulong node, Capability resource, ResourceKind kind, byte index)
        {
            s_lock.Enter();
            var found = OwnedNode(node);
            var badge = IpcServer.CallerBadge;
            var status = (ServiceRoles.Has(badge, ServiceRoles.Firmware) && kind != ResourceKind.FirmwareObjects)
                || ServiceRoles.Has(badge, ServiceRoles.FileSystem) != (kind == ResourceKind.Volume)
                || ((badge & DriverBadge) != 0) != (kind == ResourceKind.UsbInterface)
                || (kind == ResourceKind.UsbInterface && (found == null || BoundTo(found.Parent, badge)?.Instance.Driver.Kind != DriverKind.Bus)) ? Status.MissingRights
                : found == null || found.Committed ? Status.InvalidArgument : found.Add(resource, kind, index, 0, 0) ? Status.Ok : Status.QuotaExceeded;
            s_lock.Exit();
            if (status != Status.Ok)
                resource.Close();
            return status;
        }

        public Status CommitNode(ulong node)
        {
            s_lock.Enter();
            var found = OwnedNode(node);
            var status = found == null || found.Committed ? Status.InvalidArgument : Status.Ok;
            if (status == Status.Ok)
            {
                found.Committed = true;
                status = Queue(WorkKind.Bind, found, null);
            }

            s_lock.Exit();
            return status;
        }

        public Status RemoveNode(ulong node, bool surprise)
        {
            s_lock.Enter();
            var found = OwnedNode(node);
            var status = found == null ? Status.InvalidArgument : Queue(surprise ? WorkKind.SurpriseRemove : WorkKind.Remove, found, null);
            s_lock.Exit();
            return status;
        }

        public Status HasNode(ulong node)
        {
            s_lock.Enter();
            var found = OwnedNode(node);
            s_lock.Exit();
            return found == null ? Status.NotFound : Status.Ok;
        }

        public Status List(uint index, out string driver, out string version, out bool running, out uint devices)
        {
            driver = version = string.Empty;
            running = false;
            devices = 0;
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin))
                return Status.MissingRights;
            s_lock.Enter();
            if (index >= _index.Count)
            {
                s_lock.Exit();
                return Status.NotFound;
            }

            var entry = _index.At((int)index);
            var instance = RunningInstance(entry);
            running = instance != null;
            driver = entry.Name;
            // One that was replaced on the disk runs until it is loaded again (#80).
            version = running ? instance.Driver.Version : entry.Version;
            for (var i = 0; running && i < MaxNodes; i++)
            {
                if (_nodes[i] != null && _nodes[i].Instance != null && _nodes[i].Instance.Driver.Name == entry.Name && !_nodes[i].Instance.Stopping)
                    devices++;
            }

            s_lock.Exit();
            return Status.Ok;
        }

        public Status NodeAt(uint index, out ulong node, out ulong parent, out string matchKey, out string driver, out string name)
        {
            node = parent = 0;
            matchKey = driver = name = string.Empty;
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin))
                return Status.MissingRights;
            s_lock.Enter();
            Node found = null;
            for (int i = 0, at = 0; i < MaxNodes && found == null; i++)
            {
                if (_nodes[i] != null && at++ == (int)index)
                    found = _nodes[i];
            }

            if (found != null)
            {
                node = found.Id;
                parent = found.Parent;
                matchKey = found.Keys.Length == 0 ? string.Empty : found.Keys[0];
                driver = found.Instance == null ? string.Empty : found.Instance.Driver.Name;
                name = found.Name;
            }

            s_lock.Exit();
            return found == null ? Status.NotFound : Status.Ok;
        }

        public Status Kill(string driver)
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin))
                return Status.MissingRights;
            s_lock.Enter();
            var entry = _index.Find(driver);
            var instance = entry == null ? null : RunningInstance(entry);
            var process = instance == null || instance.Stopping || instance.HasEnded ? 0 : instance.Process;
            s_lock.Exit();
            if (entry == null)
                return Status.NotFound;
            // Its watcher sees the end, and the worker restarts it.
            return process == 0 ? Status.InvalidArgument : _process.Kill(process);
        }

        public Status Load(string driver) => Admin(WorkKind.Load, driver);

        public Status Unload(string driver) => Admin(WorkKind.Unload, driver);

        public Status Reload(string driver)
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin))
                return Status.MissingRights;
            s_lock.Enter();
            var entry = _index.Find(driver);
            s_lock.Exit();
            if (_disk == null || (entry != null && entry.IsBoot))
                return Admin(WorkKind.Reload, driver);
            // From the disk (#80), also one that nobody knows of yet: the log says so when it is not there.
            if (entry == null && !DotOS.Subsystems.FileNames.IsSafe(driver))
                return Status.NotFound;
            _disk.Reload(driver);
            return Status.Ok;
        }

        public Status CheckDriver(string name, MemoryObject archive, bool anyVersion, out string problem)
        {
            var status = Accept(name, archive, anyVersion, out _, out var own, out problem);
            own?.Close();
            return status;
        }

        public Status UseDriver(string name, MemoryObject archive, bool reload, out string problem)
        {
            var status = Accept(name, archive, true, out var driver, out var own, out problem);
            if (status == Status.Ok)
                Found(driver, own, reload);
            return status;
        }

        public Status InstalledDriver(string name, out string version, out bool isPartOfSystem)
        {
            version = string.Empty;
            isPartOfSystem = false;
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.DriverInstaller))
                return Status.MissingRights;
            s_lock.Enter();
            var driver = _index.Find(name);
            if (driver != null)
            {
                version = driver.Version;
                isPartOfSystem = driver.IsBoot;
            }

            s_lock.Exit();
            return driver != null ? Status.Ok : _disk == null || !_disk.IsRead ? Status.WouldBlock : Status.NotFound;
        }

        // `theirs` was moved here, and is `own` when the driver may be used.
        private Status Accept(string name, MemoryObject theirs, bool anyVersion, out IndexedDriver driver, out ProgramArchive own, out string problem)
        {
            driver = null;
            own = null;
            problem = string.Empty;
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.DriverInstaller) || _disk == null || !_disk.IsRead)
            {
                theirs.Close();
                problem = "the drivers that are installed are not known yet";
                return ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.DriverInstaller) ? Status.WouldBlock : Status.MissingRights;
            }

            var refusal = _disk.Open(name, theirs, out driver, out own);
            if (refusal != null)
            {
                problem = refusal;
                _log?.Audit("refused to install the driver " + name + ": " + refusal);
                return Status.InvalidArgument;
            }

            s_lock.Enter();
            var installed = _index.Find(name);
            var isFull = installed == null && _index.Count == DriverIndex.MaxDrivers;
            s_lock.Exit();
            var isOlder = installed != null && !anyVersion && DriverIndex.CompareVersions(driver.Version, installed.Version) < 0;
            if (!isFull && !isOlder)
                return Status.Ok;
            problem = isFull ? "there are too many drivers" : installed.Version + " is installed";
            own.Close();
            own = null;
            return isFull ? Status.QuotaExceeded : Status.AlreadyExists;
        }

        // From the disk's thread or a call; the worker does the rest.
        private void Found(IndexedDriver driver, ProgramArchive archive, bool reload)
        {
            s_lock.Enter();
            var status = Queue(new Work(WorkKind.Index, null, driver, null) { Archive = archive, Value = reload ? 1U : 0 });
            s_lock.Exit();
            if (status == Status.Ok)
                return;
            archive.Close();
            Debug.Print("no room to load " + driver.Name);
        }

        public Status Refeed(uint feeds)
        {
            if (IpcServer.CallerBadge != IDeviceManager.InitBadge)
                return Status.MissingRights;
            s_lock.Enter();
            var queued = 0;
            for (var i = 0; i < _index.Count; i++)
            {
                // One that refused a device may have stopped since, for want of any (#153).
                var driver = _index.At(i);
                if (((uint)driver.Feeds & feeds) != 0 && (RunningInstance(driver) != null || driver.RefusedDevice)
                    && Queue(WorkKind.Reload, null, driver) == Status.Ok)
                    queued++;
            }

            s_lock.Exit();
            Debug.Print("reloading " + queued + " drivers to feed a restarted subsystem");
            return Status.Ok;
        }

        public Status Publish(ulong device, Endpoint endpoint)
        {
            var badge = IpcServer.CallerBadge;
            s_lock.Enter();
            Node found = null;
            for (var i = 0; i < MaxNodes; i++)
            {
                var node = _nodes[i];
                if (node != null && node.Id == device && node.Instance != null && (badge & DriverBadge) != 0
                    && node.Instance.Number == (badge & InstanceMask))
                    found = node;
            }

            Endpoint replaced = default;
            if (found != null)
            {
                replaced = found.Published;
                found.Published = endpoint;
                // The time, so that a restarted Device goes on from there.
                var now = Clock.MonotonicNanoseconds;
                _lastPublication = now > _lastPublication ? now : _lastPublication + 1;
                found.Publication = _lastPublication;
                if (found.Name.Length == 0)
                    found.Name = found.Instance.Driver.NameFor(NameTaken);
                TellWatcher(found.Instance.Driver.ClientRole);
            }

            s_lock.Exit();
            if (found == null)
            {
                endpoint.Close();
                return Status.MissingRights;
            }

            if (replaced.IsValid)
                replaced.Close();
            Debug.Print("published " + found.Name);
            return Status.Ok;
        }

        public Status OpenSession(string name, out Endpoint session)
        {
            session = default;
            // Whoever runs the firmware's code reports devices and does not use them (#65).
            if (ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Firmware))
                return Status.MissingRights;
            s_lock.Enter();
            Node found = null;
            for (var i = 0; i < MaxNodes; i++)
            {
                if (_nodes[i] != null && _nodes[i].Name == name)
                    found = _nodes[i];
            }

            var status = found == null ? Status.NotFound : !found.Published.IsValid ? Status.WouldBlock
                : found.Instance.Driver.ClientRole is var role && role != 0 && !ServiceRoles.Has(IpcServer.CallerBadge, role) ? Status.MissingRights : Status.Ok;
            if (status == Status.Ok)
                session = found.Published.ForSending(++_nextSession, out status);
            s_lock.Exit();

            // The reply gives the caller a copy; Device's own goes once the reply has (.learnings: minted for a reply).
            if (status == Status.Ok)
                IpcServer.ReleaseAfterReply(session.Handle);
            return status;
        }

        public Status NextPublished(ulong after, out string name, out ulong publication, out ulong node, out bool isLeaving)
        {
            name = string.Empty;
            publication = node = 0;
            isLeaving = false;
            var role = FollowerRole(IpcServer.CallerBadge);
            if (role == 0)
                return Status.MissingRights;
            s_lock.Enter();
            Node found = null;
            foreach (var each in _nodes)
            {
                if (IsPublishedFor(each, role) && each.Publication > after && (found == null || each.Publication < found.Publication))
                    found = each;
            }

            if (found != null)
            {
                name = found.Name;
                publication = found.Publication;
                node = found.Id;
                isLeaving = found.Leaving != Leaving.No;
            }

            s_lock.Exit();
            return found == null ? Status.NotFound : Status.Ok;
        }

        public Status WatchPublished(Notification changed)
        {
            var role = FollowerRole(IpcServer.CallerBadge);
            if (role == 0)
            {
                changed.Close();
                return Status.MissingRights;
            }

            s_lock.Enter();
            var replaced = WatcherOf(role);
            if (role == ServiceRoles.Storage)
                _blockWatcher = changed;
            else if (role == ServiceRoles.FileSystem)
                _volumeWatcher = changed;
            else if (role == ServiceRoles.Display)
                _displayWatcher = changed;
            else
                _netWatcher = changed;
            TellWatcher(role);
            s_lock.Exit();
            if (replaced.IsValid)
                replaced.Close();
            return Status.Ok;
        }

        // The one of the roles that follow published devices which the caller has; 0 for none.
        private static ulong FollowerRole(ulong badge) => ServiceRoles.Has(badge, ServiceRoles.Storage) ? ServiceRoles.Storage
            : ServiceRoles.Has(badge, ServiceRoles.FileSystem) ? ServiceRoles.FileSystem
            : ServiceRoles.Has(badge, ServiceRoles.Display) ? ServiceRoles.Display
            : ServiceRoles.Has(badge, ServiceRoles.Network) ? ServiceRoles.Network : 0;

        private Notification WatcherOf(ulong role) => role == ServiceRoles.Storage ? _blockWatcher : role == ServiceRoles.FileSystem ? _volumeWatcher
            : role == ServiceRoles.Display ? _displayWatcher : role == ServiceRoles.Network ? _netWatcher : default;

        private static bool IsPublishedFor(Node node, ulong role) =>
            node != null && node.Published.IsValid && node.Instance != null && node.Instance.Driver.ClientRole == role;

        private static bool IsBlockDevice(Node node) => IsPublishedFor(node, ServiceRoles.Storage);

        // With the lock held.
        private void TellWatcher(ulong role)
        {
            var watcher = WatcherOf(role);
            if (watcher.IsValid)
                watcher.Signal(IDeviceManager.PublishedChangedBit);
        }

        public Status RemoveAll(Notification done)
        {
            var badge = IpcServer.CallerBadge;
            if (!ServiceRoles.Has(badge, ServiceRoles.FileSystem))
            {
                done.Close();
                return Status.MissingRights;
            }

            var status = Status.Ok;
            var last = -1;
            s_lock.Enter();
            for (var i = 0; i < MaxNodes; i++)
                last = _nodes[i] != null && _nodes[i].Owner == badge ? i : last;
            for (var i = 0; i <= last && status == Status.Ok; i++)
            {
                if (_nodes[i] != null && _nodes[i].Owner == badge)
                    status = Queue(new Work(WorkKind.Remove, _nodes[i], null, null) { Done = i == last ? done : default });
            }

            s_lock.Exit();
            if (last < 0)
                done.Signal(IDeviceManager.EjectedBit);
            if (last < 0 || status != Status.Ok)
                done.Close();
            return status;
        }

        public Status UsePackages(MemoryObject packages)
        {
            if (IpcServer.CallerBadge != IDeviceManager.InitBadge || _indexed)
            {
                packages.Close();
                return _indexed ? Status.AlreadyExists : Status.MissingRights;
            }

            var archive = ProgramArchive.Open(packages, out var status);
            if (status != Status.Ok)
                return status;
            var index = Packages.BuildIndex(archive, _log == null ? null : text => _log.Audit(text));
            var key = Packages.KeyIn(archive);
            s_lock.Enter();
            _index = index;
            _indexed = true;
            // What was reported before there was any driver, by a FileSystem that outlived the Device before this one (#161).
            for (var i = 0; i < MaxNodes; i++)
            {
                if (_nodes[i] != null && _nodes[i].Committed && _nodes[i].Instance == null)
                    Queue(WorkKind.Bind, _nodes[i], null);
            }

            s_lock.Exit();
            Debug.Print("" + index.Count + " drivers indexed");
            if (key == null || !_files.IsValid)
                return Status.Ok;
            _disk = new DiskDrivers(_files, key, IsBoot, Found, StayAsItIs, text => _log?.Audit(text));
            _disk.Start();
            return Status.Ok;
        }

        private bool IsBoot(string name)
        {
            s_lock.Enter();
            var entry = _index.Find(name);
            s_lock.Exit();
            return entry != null && entry.IsBoot;
        }

        // It was to be read again, and is not on the disk or not whole: what is in memory is loaded again.
        private void StayAsItIs(string name)
        {
            s_lock.Enter();
            var entry = _index.Find(name);
            if (entry != null)
                Queue(WorkKind.Reload, null, entry);
            s_lock.Exit();
            Debug.Print("no driver " + name + " on the disk can be used" + (entry != null ? "; it stays the one it was" : string.Empty));
        }

        /// <summary>Device is stopping: every driver instance ends with it, not left running on its own.</summary>
        public void StopAll()
        {
            for (var i = 0; i < MaxInstances; i++)
            {
                s_lock.Enter();
                var instance = _instances[i];
                if (instance != null)
                    instance.Stopping = true;
                s_lock.Exit();
                if (instance != null)
                    End(instance);
            }
        }

        public Status UseServices(Endpoint input, Endpoint time, Endpoint console)
        {
            if (IpcServer.CallerBadge != IDeviceManager.InitBadge || _services[0].IsValid)
            {
                input.Close();
                time.Close();
                console.Close();
                return Status.MissingRights;
            }

            _services[0] = input;
            _services[1] = time;
            _services[2] = console;
            return Status.Ok;
        }

        public Status StartPlatform()
        {
            if (IpcServer.CallerBadge != IDeviceManager.InitBadge || !_root.IsValid)
                return Status.MissingRights;
            StartFramebuffer();
            StartBootClock();
            // The ACPI subsystem reports the devices of a machine with ACPI tables (#65).
            if (_root.CopyFirmware(false, out var tables) == Status.Ok)
            {
                tables.Close();
                return Status.Ok;
            }

            // Each bind moves a fresh copy to the driver, since a memory object cannot be shared (P4).
            const string key = "bus:platform-dt";
            const ulong deviceTree = 2;
            var status = _root.CopyFirmware(true, out tables);
            if (status != Status.Ok)
                return status;
            tables.Close();
            s_lock.Enter();
            var slot = Free(_nodes);
            Node node = null;
            if (slot >= 0)
            {
                node = new Node(++_nextNode, 0, new[] { key }, 0) { Committed = true };
                node.Add(default, ResourceKind.Firmware, 0, deviceTree, 0);
                _nodes[slot] = node;
                status = Queue(WorkKind.Bind, node, null);
            }

            s_lock.Exit();
            if (node == null)
                return Status.QuotaExceeded;

            Debug.Print("platform node " + node.Id + " (" + key + ")");
            return status;
        }

        // The boot framebuffer (#55), when the kernel has one: its registers carved, and its description given at each bind.
        private void StartFramebuffer()
        {
            if (_root.CopyFirmware(3, out var description) != Status.Ok)
                return;
            var bytes = description.ReadAll(out var read);
            description.Close();
            if (read != Status.Ok || bytes == null || bytes.Length < 56)
                return;
            var physical = U64(bytes, 8);
            var size = U64(bytes, 32) * U64(bytes, 24);
            const ulong page = 4096;
            if (size == 0)
                return;
            var status = _root.CarveMmio(physical & ~(page - 1), (physical % page + size + page - 1) / page, out var region);
            if (status != Status.Ok)
            {
                Debug.Print("the boot framebuffer could not be carved: " + ((ulong)status).ToString());
                return;
            }

            s_lock.Enter();
            var slot = Free(_nodes);
            if (slot >= 0)
            {
                var node = new Node(++_nextNode, 0, new[] { "bus:boot-framebuffer" }, 0) { Committed = true };
                node.Add(new Capability(region.Handle), ResourceKind.Mmio, 0, physical, size);
                node.Add(default, ResourceKind.Firmware, 0, 3, 0);
                _nodes[slot] = node;
                Queue(WorkKind.Bind, node, null);
            }

            s_lock.Exit();
            if (slot < 0)
                region.Close();
        }

        // The date at boot (#55), when Limine had one: a node carrying only its description, for boot-clock to give Time.
        private void StartBootClock()
        {
            if (_root.CopyFirmware(4, out var probe) != Status.Ok)
                return;
            probe.Close();
            s_lock.Enter();
            var slot = Free(_nodes);
            if (slot >= 0)
            {
                var node = new Node(++_nextNode, 0, new[] { "bus:boot-clock" }, 0) { Committed = true };
                node.Add(default, ResourceKind.Firmware, 0, 4, 0);
                _nodes[slot] = node;
                Queue(WorkKind.Bind, node, null);
            }

            s_lock.Exit();
        }

        // On the worker thread only, so no lock: each driver's writer and section are minted once and kept across restarts.
        private DriverOwn MintLogAndConfig(IndexedDriver driver)
        {
            DriverOwn own = null;
            for (var i = 0; i < _own.Count && own == null; i++)
            {
                if (_own[i].Name == driver.Name)
                    own = _own[i];
            }

            if (own == null)
            {
                own = new DriverOwn { Name = driver.Name };
                _own.Add(own);
            }

            if (!own.Writer.IsValid && _log != null && _log.Mint("driver." + driver.Name, 0, out var writer) == Status.Ok)
                own.Writer = writer;
            if (!own.Section.IsValid && _config != null && _config.Section("driver." + driver.Name, driver.ManifestText, out var section) == Status.Ok)
                own.Section = section;
            return own;
        }

        private static string Hex(ulong value)
        {
            var digits = new char[16];
            for (var i = 15; i >= 0; i--, value >>= 4)
                digits[i] = "0123456789abcdef"[(int)(value & 0xF)];
            return new string(digits);
        }

        // A driver's Log writer and Config section (#60).
        private sealed class DriverOwn
        {
            public string Name;
            public Endpoint Writer;
            public Endpoint Section;
        }

        private void GiveOwn(Instance instance, Node node, Endpoint own, byte index)
        {
            if (!own.IsValid)
                return;
            var copy = own.Duplicate(Rights.Send | Rights.Transfer, out var status);
            if (status == Status.Ok)
                status = Give(instance, node, new Capability(copy.Handle), ResourceKind.Service, index, 0, 0);
            if (status != Status.Ok)
                Debug.Print("could not give " + instance.Driver.Name + " its Log writer or Config section: " + ((ulong)status).ToString());
        }

        // One resource to a driver. `made` was made to be sent: the driver has its own copy, still under the original that
        // Device revokes, so this one closes with the call (#141), on the thread that makes it, however late it ends.
        private Status Give(Instance instance, Node node, Capability made, ResourceKind kind, byte index, ulong a, ulong b) =>
            Guarded(instance, "GiveResource", () =>
            {
                var status = instance.Control.GiveResource(node.Id, made, kind, index, a, b);
                if (made.IsValid)
                    made.Close();
                return status;
            });

        private static ulong U64(byte[] bytes, int at)
        {
            ulong value = 0;
            for (var i = 7; i >= 0; i--)
                value = value << 8 | bytes[at + i];
            return value;
        }

        public Status ReportChild(ulong parent, string matchKeys, out ulong child)
        {
            child = 0;
            var badge = IpcServer.CallerBadge;
            var keys = SplitLines(matchKeys);
            if (keys.Length == 0)
                return Status.InvalidArgument;
            var isFileSystem = ServiceRoles.Has(badge, ServiceRoles.FileSystem);
            if (isFileSystem && !AreVolumeKeys(keys))
                return Status.MissingRights;
            s_lock.Enter();
            // These two report what is under no other device, and name it.
            var isNamed = isFileSystem || ServiceRoles.Has(badge, ServiceRoles.Firmware);
            var known = isNamed ? FindNamed(badge, keys[keys.Length - 1]) : null;
            if (known != null && !known.Committed)
            {
                // Its reporter ended while it was describing this one, and starts over.
                s_lock.Exit();
                Remove(known, surprise: false);
                s_lock.Enter();
                known = null;
            }

            var status = known != null ? Status.AlreadyExists : isNamed ? parent == 0 ? Status.Ok : Status.InvalidArgument
                : BoundTo(parent, badge) == null ? Status.MissingRights : Status.Ok;
            var slot = status == Status.Ok ? Free(_nodes) : -1;
            if (status == Status.Ok && slot < 0)
                status = Status.QuotaExceeded;
            if (status == Status.Ok)
            {
                child = ++_nextNode;
                _nodes[slot] = new Node(child, badge, keys, parent) { ReportedByDriver = true };
            }

            s_lock.Exit();
            return status;
        }

        // Those of a filesystem driver, and the volume's name last: FileSystem gives no other driver anything.
        private static bool AreVolumeKeys(string[] keys)
        {
            for (var i = 0; i < keys.Length - 1; i++)
            {
                if (!keys[i].StartsWith("fs:") && !keys[i].StartsWith("fs-type:"))
                    return false;
            }

            return keys[keys.Length - 1].StartsWith("volume:");
        }

        // Under the lock: the reporter's device whose last key is `name`.
        private Node FindNamed(ulong owner, string name)
        {
            for (var i = 0; i < MaxNodes; i++)
            {
                if (_nodes[i] != null && _nodes[i].Owner == owner && _nodes[i].Keys[_nodes[i].Keys.Length - 1] == name)
                    return _nodes[i];
            }

            return null;
        }

        public Status RouteInterrupt(ulong node, uint source, uint line, bool level, bool activeLow)
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Firmware))
                return Status.MissingRights;
            s_lock.Enter();
            var bridge = OwnedNode(node);
            var status = bridge == null || bridge.Committed ? Status.InvalidArgument : bridge.Routes.Count >= MaxRoutes ? Status.QuotaExceeded : Status.Ok;
            if (status == Status.Ok)
                bridge.Routes.Add(new Route(source, line, level, activeLow));
            s_lock.Exit();
            return status;
        }

        public Status DescribeResource(ulong child, ResourceKind kind, ulong a, ulong b, ulong c, byte index)
        {
            s_lock.Enter();
            var node = OwnedNode(child);
            var parent = node == null ? null : Find(node.Parent);
            s_lock.Exit();
            if (node == null || node.Committed || !node.ReportedByDriver)
                return Status.InvalidArgument;
            var isRouted = kind == ResourceKind.PciInterrupt;
            if (isRouted)
            {
                // The routes no longer change once the bridge has a driver, which is what asks.
                Route route = null;
                for (var i = 0; parent != null && i < parent.Routes.Count && route == null; i++)
                    route = parent.Routes[i].Source == a ? parent.Routes[i] : null;
                if (route == null)
                    return Status.NotFound;
                kind = ResourceKind.Irq;
                a = route.Line;
                b = route.IsLevel ? 1UL : 0;
                c = (route.IsActiveLow ? IrqCarveFlags.ActiveLow : 0) | (route.IsLevel ? IrqCarveFlags.Shared : 0);
            }

            var refusal = CheckAgainstParent(parent, kind, a, b, isRouted);
            Capability carved = default;
            // Without a driver for it the hardware stays free; Bind carves it if there is one later.
            var status = refusal != null ? Status.MissingRights : _index.Best(node.Keys, out _) == null ? Status.Ok : Carve(kind, a, b, c, out carved);
            if (status != Status.Ok)
            {
                Debug.Print("refused " + Describe(kind, a, b) + " of node " + child + ": " + (refusal ?? ((ulong)status).ToString()));
                return status;
            }

            s_lock.Enter();
            var added = node.Add(carved, kind, index, a, b, c);
            s_lock.Exit();
            if (added)
                return Status.Ok;
            if (carved.IsValid)
                carved.Close();
            return Status.QuotaExceeded;
        }

        public Status CommitChild(ulong child)
        {
            s_lock.Enter();
            var node = OwnedNode(child);
            var status = node == null || node.Committed || !node.ReportedByDriver ? Status.InvalidArgument : Status.Ok;
            s_lock.Exit();
            if (status != Status.Ok)
                return status;

            // When the last Device died its drivers were killed, and their devices may still have their queues, in memory that is somebody
            // else's now (#169). A bus reports all it has before the first of them gets a driver, whose own reset would be too late for the rest.
            // One without a driver gets it from the disk later (#80), and must not go on until then.
            if (_nextNode > NodesForOne || _index.Best(node.Keys, out _) != null)
                ForConfiguration(node, function => function.Disable(PciCommand.BusMaster));
            s_lock.Enter();
            if (node.Committed || node.Removed)
                status = Status.InvalidArgument;
            if (status == Status.Ok)
            {
                node.Committed = true;
                status = Queue(WorkKind.Bind, node, null);
            }

            s_lock.Exit();
            return status;
        }

        public Status ReleaseResource(ulong device, ResourceKind kind, byte index)
        {
            s_lock.Enter();
            var node = BoundTo(device, IpcServer.CallerBadge);
            var at = -1;
            for (var i = 0; node != null && i < node.Count; i++)
            {
                if (node.Kinds[i] == kind && node.Indexes[i] == index && node.Resources[i].IsValid)
                    at = i;
            }

            var resource = at < 0 ? default : node.Resources[at];
            if (at >= 0)
                node.Resources[at] = default;          // its description stays, for its children's checks
            s_lock.Exit();
            if (at < 0)
                return Status.InvalidArgument;
            resource.Revoke();
            resource.Close();
            return Status.Ok;
        }

        // A bus driver's child resource, carved from the root.
        private Status Carve(ResourceKind kind, ulong a, ulong b, ulong c, out Capability carved)
        {
            carved = default;
            const ulong page = 4096;
            Status status;
            switch (kind)
            {
                case ResourceKind.Mmio:
                case ResourceKind.PciConfig:
                {
                    var first = a & ~(page - 1);
                    var pages = (a + b - first + page - 1) / page;
                    if (b == 0)
                        return Status.InvalidArgument;
                    status = _root.CarveMmio(first, pages, out var region);
                    carved = new Capability(region.Handle);
                    return status;
                }

                case ResourceKind.IoPorts:
                    status = _root.CarvePorts(a, b, out var ports);
                    carved = new Capability(ports.Handle);
                    return status;
                case ResourceKind.Irq:
                    if (a > uint.MaxValue)
                        return Status.InvalidArgument;
                    status = _root.CarveIrq((uint)a, b == 1, c, out var line);
                    carved = new Capability(line.Handle);
                    return status;
                case ResourceKind.Grant:
                    if (a > uint.MaxValue)
                        return Status.InvalidArgument;
                    status = _root.CarveGrant((uint)a, b, c, out var grant);
                    carved = new Capability(grant.Handle);
                    return status;
                case ResourceKind.BusRange:
                    return a <= b && b <= 255 ? Status.Ok : Status.InvalidArgument;
                case ResourceKind.NativeHotPlug:
                case ResourceKind.Slot:
                    return Status.Ok;
                case ResourceKind.NetworkAddress:
                    // Nobody's, or that of several.
                    return a != 0 && a >> 48 == 0 && (a & 1) == 0 ? Status.Ok : Status.InvalidArgument;
                default:
                    return Status.InvalidArgument;
            }
        }

        // Under a PCI host bridge (a parent with a bus range), a configuration page must lie in its ECAM window and a grant's
        // requester id on its buses, and an interrupt line must be one that it routes. Null when allowed; otherwise why not.
        private static string CheckAgainstParent(Node parent, ResourceKind kind, ulong a, ulong b, bool isRouted)
        {
            if (parent == null || !parent.TryDescription(ResourceKind.BusRange, out var firstBus, out var lastBus))
                return null;
            if (kind == ResourceKind.Grant && ((a >> 8) < firstBus || (a >> 8) > lastBus))
                return "a requester id off its host bridge's buses";
            if (kind == ResourceKind.Irq && !isRouted)
                return "an interrupt line that its host bridge does not route";
            if (kind == ResourceKind.PciConfig)
            {
                if (!parent.TryDescription(ResourceKind.Mmio, out var window, out var windowBytes))
                    return "no ECAM window to check a configuration page against";
                if (a < window || a + b > window + windowBytes || a + b < a)
                    return "a configuration page outside its host bridge's ECAM window";
            }

            return null;
        }

        // Under the lock: the node `id` names, if the driver with `badge` has it.
        private Node BoundTo(ulong id, ulong badge)
        {
            var node = Find(id);
            return node != null && node.Instance != null && (badge & DriverBadge) != 0 && node.Instance.Number == (badge & InstanceMask) ? node : null;
        }

        // Under the lock.
        private Node Find(ulong id)
        {
            for (var i = 0; i < MaxNodes; i++)
            {
                if (_nodes[i] != null && _nodes[i].Id == id)
                    return _nodes[i];
            }

            return null;
        }

        public Status NotifyDevice(string name, uint value) => QueueEvent(WorkKind.Notify, name, 0, 0, value, default);

        public Status SlotEvent(ulong device, uint bus, uint slot, bool eject)
        {
            s_lock.Enter();
            var node = BoundTo(device, IpcServer.CallerBadge);
            var status = node == null ? Status.MissingRights
                : Queue(new Work(eject ? WorkKind.EjectSlot : WorkKind.CheckSlot, node, null, null) { Bus = bus, Slot = slot });
            s_lock.Exit();
            return status;
        }

        public Status Eject(string name, Notification done)
        {
            var status = ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin) ? Status.Ok : Status.MissingRights;
            s_lock.Enter();
            Node node = null;
            for (var i = 0; status == Status.Ok && i < MaxNodes; i++)
            {
                if (_nodes[i] != null && _nodes[i].Name == name)
                    node = _nodes[i];
            }

            if (status == Status.Ok)
                status = node == null ? Status.NotFound : Status.NotImplemented;
            // The nearest that comes out: a disk on its own port and not its controller's card, but the card for a disk that is fixed to it.
            for (; node != null && status != Status.Ok; node = Find(node.Parent))
            {
                for (var i = 0; i < node.Count; i++)
                {
                    if (node.Kinds[i] != ResourceKind.Slot || node.B[i] == 0 || !(Find(node.Parent) is { } owner))
                        continue;
                    status = Status.Ok;
                    _asked = new Work(WorkKind.EjectSlot, owner, null, null) { Bus = (uint)(node.A[i] >> 8), Slot = (uint)(node.A[i] & 0xFF), Done = done };
                }
            }

            if (status == Status.Ok)
                status = Queue(_asked);
            s_lock.Exit();
            if (status != Status.Ok && done.IsValid)
                done.Close();
            return status;
        }

        public Status CheckSlot(string bridge, uint bus, uint slot) => QueueEvent(WorkKind.CheckSlot, bridge, bus, slot, 0, default);

        public Status EjectSlot(string bridge, uint bus, uint slot, Notification done) => QueueEvent(WorkKind.EjectSlot, bridge, bus, slot, 0, done);

        public Status EjectDevice(string name, bool surprise, Notification done) =>
            QueueEvent(surprise ? WorkKind.SurpriseRemove : WorkKind.Remove, name, 0, 0, 0, done);

        // What the firmware says of a device it reported (#66). `done` is signalled when it is dealt with, and closed.
        private Status QueueEvent(WorkKind kind, string name, uint bus, uint slot, uint value, Notification done)
        {
            var badge = IpcServer.CallerBadge;
            s_lock.Enter();
            var node = ServiceRoles.Has(badge, ServiceRoles.Firmware) ? FindNamed(badge, name) : null;
            var status = !ServiceRoles.Has(badge, ServiceRoles.Firmware) ? Status.MissingRights : node == null ? Status.NotFound
                : Queue(new Work(kind, node, null, null) { Bus = bus, Slot = slot, Value = value, Done = done });
            s_lock.Exit();
            if (status != Status.Ok && done.IsValid)
                done.Close();
            return status;
        }

        public Status OpenConfiguration(ulong device, uint requesterId, out Capability page)
        {
            page = default;
            s_lock.Enter();
            var bridge = BoundTo(device, IpcServer.CallerBadge);
            ulong first = 0, last = 0, window = 0, bytes = 0;
            var isBridge = bridge != null && bridge.TryDescription(ResourceKind.BusRange, out first, out last)
                && bridge.TryDescription(ResourceKind.Mmio, out window, out bytes);
            var bus = requesterId >> 8;
            var at = window + ((ulong)(requesterId & 0xFFFF) - (first << 8)) * ConfigurationBytes;
            var status = !isBridge ? Status.MissingRights
                : bus < first || bus > last || at < window || at + ConfigurationBytes > window + bytes ? Status.InvalidArgument : Status.NotFound;
            // A child that has the page shares it: carving it twice is refused.
            for (var i = 0; status == Status.NotFound && i < MaxNodes; i++)
            {
                for (var r = 0; _nodes[i] != null && _nodes[i].Parent == device && r < _nodes[i].Count; r++)
                {
                    if (_nodes[i].Kinds[r] == ResourceKind.PciConfig && _nodes[i].A[r] == at && _nodes[i].Resources[r].IsValid)
                        page = _nodes[i].Resources[r].Duplicate(RightsFor(ResourceKind.PciConfig), out status);
                }
            }

            s_lock.Exit();
            if (status == Status.NotFound)
                status = Carve(ResourceKind.PciConfig, at, ConfigurationBytes, 0, out page);
            if (status == Status.Ok)
                IpcServer.ReleaseAfterReply(page.Handle);
            return status;
        }

        private Status Admin(WorkKind kind, string driver)
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin))
                return Status.MissingRights;
            s_lock.Enter();
            var entry = _index.Find(driver);
            var status = entry == null ? Status.NotFound : Queue(kind, null, entry);
            s_lock.Exit();
            return status;
        }

        // The worker: every call into a driver happens here, one piece of work at a time.
        private void Worker()
        {
            while (true)
            {
                var waited = _workReady.Wait(IdleCheckNanoseconds, out _);
                if (waited != Status.Ok && waited != Status.TimedOut)
                    return;
                while (TryDequeue(out var work))
                {
                    switch (work.Kind)
                    {
                        case WorkKind.Bind:
                            Bind(work.Node);
                            break;
                        case WorkKind.Remove:
                        case WorkKind.SurpriseRemove:
                            if (!work.Node.Removed)
                                Remove(work.Node, work.Kind == WorkKind.SurpriseRemove);
                            Finish(work, isDone: true);
                            break;
                        case WorkKind.Notify:
                            Notify(work.Node, work.Value);
                            break;
                        case WorkKind.CheckSlot:
                            CheckSlot(work);
                            break;
                        case WorkKind.EjectSlot:
                            BeginEjection(work);
                            break;
                        case WorkKind.Ejected:
                            EndEjection(work, isEmpty: true);
                            break;
                        case WorkKind.Load:
                            EnsureRunning(work.Driver);
                            break;
                        case WorkKind.Unload:
                            Unload(work.Driver);
                            work.Driver.RefusedDevice = false;      // an admin's Unload: no restarted subsystem starts it again
                            break;
                        case WorkKind.Reload:
                            Reload(work.Driver);
                            break;
                        case WorkKind.Index:
                            Index(work.Driver, work.Archive, work.Value != 0);
                            break;
                        case WorkKind.Sleep:
                            Sleep(work);
                            break;
                        case WorkKind.Restart:
                            Restart(work.Instance);
                            break;
                    }
                }

                AdvanceEjections();
                StopIdleInstances();
            }
        }

        private static void Finish(Work work, bool isDone)
        {
            if (!work.Done.IsValid)
                return;
            work.Done.Signal(isDone ? IDeviceManager.EjectedBit : IDeviceManager.NotEjectedBit);
            work.Done.Close();
        }

        private void Notify(Node node, uint value)
        {
            var instance = node.Removed ? null : node.Instance;
            if (instance == null)
                return;
            var status = Guarded(instance, "Notify", () => instance.Control.Notify(node.Id, value));
            if (status != Status.Ok)
                Debug.Print("" + instance.Driver.Name + " did not take a notification of node " + node.Id + ": " + ((ulong)status).ToString());
        }

        private void CheckSlot(Work work)
        {
            var instance = work.Node.Removed ? null : work.Node.Instance;
            // A bridge without a driver has no devices; one that starts looks at every slot.
            if (instance == null)
                return;
            RemoveGone(work);
            var status = Guarded(instance, "CheckSlot", () => instance.Control.CheckSlot(work.Node.Id, work.Bus, work.Slot));
            if (status == Status.WouldBlock && work.Value < MostChecks)
            {
                // Behind the removals that the driver just asked for.
                s_lock.Enter();
                status = Queue(new Work(WorkKind.CheckSlot, work.Node, null, null) { Bus = work.Bus, Slot = work.Slot, Value = work.Value + 1 });
                s_lock.Exit();
            }

            if (status != Status.Ok)
                Debug.Print("" + instance.Driver.Name + " did not look at slot " + work.Bus + ":" + work.Slot + ": " + ((ulong)status).ToString());
        }

        // Only a function's own driver can look at it while it has the configuration page (#159).
        private void RemoveGone(Work work)
        {
            var nodes = new System.Collections.Generic.List<Node>();
            s_lock.Enter();
            foreach (var node in _nodes)
            {
                if (node != null && node.Parent == work.Node.Id && !node.Removed && node.Instance != null && IsInSlot(node, work))
                    nodes.Add(node);
            }

            s_lock.Exit();
            foreach (var node in nodes)
            {
                var instance = node.Instance;
                if (node.Removed || instance == null)
                    continue;
                var isThere = true;
                var status = Guarded(instance, "HasDevice", () => instance.Control.HasDevice(node.Id, out isThere));
                if (status == Status.Ok && !isThere)
                    Remove(node, surprise: true);
            }
        }

        // Storage lets go of the slot's disks first (#72): everything goes on meanwhile, and Storage's answers wake the worker.
        private void BeginEjection(Work work)
        {
            foreach (var other in _ejections)
            {
                if (other.Node != work.Node || other.Bus != work.Bus || other.Slot != work.Slot)
                    continue;
                Finish(work, isDone: false);
                return;
            }

            work.Deadline = Clock.MonotonicNanoseconds + ReleaseNanoseconds;
            _ejections.Add(work);
        }

        private void AdvanceEjections()
        {
            for (var i = _ejections.Count - 1; i >= 0; i--)
            {
                var work = _ejections[i];
                var isRefused = false;
                var isWaiting = false;
                s_lock.Enter();
                // Afresh each time: disks go by surprise, and one that a driver has just published is there too.
                foreach (var node in _nodes)
                {
                    if (!IsBlockDevice(node) || !_blockWatcher.IsValid || !IsInSlot(node, work))
                        continue;
                    if (node.Leaving == Leaving.No)
                    {
                        node.Leaving = Leaving.Asked;
                        TellWatcher(ServiceRoles.Storage);
                    }

                    isRefused |= node.Leaving == Leaving.Refused;
                    isWaiting |= node.Leaving == Leaving.Asked;
                }

                s_lock.Exit();
                if (isWaiting && !isRefused && Clock.MonotonicNanoseconds >= work.Deadline)
                {
                    Debug.Print("Storage did not let go of slot " + work.Bus + ":" + work.Slot + " in time");
                    isRefused = true;
                }

                if (isWaiting && !isRefused)
                    continue;
                _ejections.RemoveAt(i);
                if (isRefused)
                    EndEjection(work, isEmpty: false);
                else
                    EjectSlot(work);
            }
        }

        // Under the lock: whether the node, or one above it, sits in the slot.
        private bool IsInSlot(Node node, Work work)
        {
            for (var at = node; at != null; at = Find(at.Parent))
            {
                for (var i = 0; at.Parent == work.Node.Id && i < at.Count; i++)
                {
                    if (at.Kinds[i] == ResourceKind.Slot && at.A[i] == (work.Bus << 8 | work.Slot))
                        return true;
                }
            }

            return false;
        }

        // The driver takes the power off the slot, or has it as before; Storage takes what stays back.
        private void EndEjection(Work work, bool isEmpty)
        {
            s_lock.Enter();
            var isKept = false;
            for (var i = 0; !isEmpty && i < MaxNodes; i++)
            {
                if (_nodes[i] == null || _nodes[i].Leaving == Leaving.No || !IsInSlot(_nodes[i], work))
                    continue;
                _nodes[i].Leaving = Leaving.No;
                isKept = true;
            }

            if (isKept)
                TellWatcher(ServiceRoles.Storage);
            s_lock.Exit();
            var instance = work.Node.Removed ? null : work.Node.Instance;
            if (instance != null)
            {
                var status = Guarded(instance, "EjectEnded", () => instance.Control.EjectEnded(work.Node.Id, work.Bus, work.Slot, isEmpty));
                if (status != Status.Ok)
                    Debug.Print("" + instance.Driver.Name + " did not finish the ejection of slot " + work.Bus + ":" + work.Slot + ": " + ((ulong)status).ToString());
            }

            Finish(work, isEmpty);
        }

        public Status ReleaseBlockDevice(ulong publication, Status status)
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Storage))
                return Status.MissingRights;
            s_lock.Enter();
            var isKnown = false;
            foreach (var node in _nodes)
            {
                if (!IsBlockDevice(node) || node.Publication != publication || node.Leaving != Leaving.Asked)
                    continue;
                node.Leaving = status == Status.Ok ? Leaving.Released : Leaving.Refused;
                isKnown = true;
            }

            _workReady.Signal(WorkBit);
            s_lock.Exit();
            return isKnown ? Status.Ok : Status.NotFound;
        }

        private void EjectSlot(Work work)
        {
            var instance = work.Node.Removed ? null : work.Node.Instance;
            // Without a driver the bridge has no devices left.
            var status = instance == null ? Status.Ok : Guarded(instance, "EjectSlot", () => instance.Control.EjectSlot(work.Node.Id, work.Bus, work.Slot));
            if (status == Status.Ok)
            {
                // Behind the removals that the driver just asked for.
                s_lock.Enter();
                status = Queue(new Work(WorkKind.Ejected, work.Node, null, null) { Bus = work.Bus, Slot = work.Slot, Done = work.Done });
                s_lock.Exit();
            }

            if (status != Status.Ok)
                EndEjection(work, isEmpty: false);
        }

        // #57: an instance whose last device went IdleNanoseconds ago, with none since, is stopped.
        private void StopIdleInstances()
        {
            var now = Clock.MonotonicNanoseconds;
            for (var i = 0; i < MaxInstances; i++)
            {
                s_lock.Enter();
                var instance = _instances[i];
                var idle = instance != null && !instance.Stopping && instance.IdleSince != 0 && now - instance.IdleSince >= IdleNanoseconds
                    && CountNodes(instance) == 0;
                s_lock.Exit();
                if (!idle)
                    continue;
                Debug.Print("stopping " + instance.Driver.Name + ", idle with no devices");
                Unload(instance);
            }
        }

        // Under the lock: whether a current node has the name.
        private bool NameTaken(string name)
        {
            for (var i = 0; i < MaxNodes; i++)
            {
                if (_nodes[i] != null && _nodes[i].Name == name)
                    return true;
            }

            return false;
        }

        // For the log, where a network card's address does not belong: it tells one machine from all others.
        private static string Describe(ResourceKind kind, ulong a, ulong b) => "resource " + ((ulong)kind).ToString() +
            (kind == ResourceKind.NetworkAddress ? string.Empty : " (" + a.ToString() + ", " + b.ToString() + ")");

        // Under the lock.
        private int CountNodes(Instance instance)
        {
            var count = 0;
            for (var i = 0; i < MaxNodes; i++)
            {
                if (_nodes[i] != null && _nodes[i].Instance == instance)
                    count++;
            }

            return count;
        }

        // What a node a bus driver reported describes but does not hold: its last driver gave it back, or it had none (#156).
        private void CarveMissing(Node node)
        {
            for (var i = 0; node.ReportedByDriver && i < node.Count; i++)
            {
                if (node.Resources[i].IsValid || node.Kinds[i] is ResourceKind.BusRange or ResourceKind.NativeHotPlug or ResourceKind.Slot or ResourceKind.FirmwareObjects or ResourceKind.Volume or ResourceKind.UsbInterface or
                    ResourceKind.NetworkAddress)
                    continue;
                var status = Carve(node.Kinds[i], node.A[i], node.B[i], node.C[i], out var carved);
                if (status == Status.Ok)
                    node.Resources[i] = carved;
                else
                    Debug.Print("refused " + Describe(node.Kinds[i], node.A[i], node.B[i]) + " of node " + node.Id + ": " + ((ulong)status).ToString());
            }
        }

        private void Bind(Node node)
        {
            if (node.Instance != null || node.Removed)
                return;
            var driver = _index.Best(node.Keys, out var key);
            if (driver == null)
            {
                Debug.Print("no driver for node " + node.Id + " (" + node.Keys[0] + ")");
                return;
            }

            var instance = EnsureRunning(driver);
            if (instance == null)
                return;
            CarveMissing(node);
            for (var i = 0; i < node.Count; i++)
            {
                var kind = node.Kinds[i];
                if (!Allowed(driver, kind))
                    continue;
                var made = Status.Ok;
                Capability child = default;
                if (kind == ResourceKind.Firmware)
                {
                    made = _root.CopyFirmware(node.A[i], out var copy);
                    child = new Capability(copy.Handle);
                }
                else if (node.Resources[i].IsValid)
                {
                    child = node.Resources[i].Duplicate(RightsFor(kind) | (driver.ProvidesDisplays && kind == ResourceKind.Mmio ? ForHandingOn : 0), out made);
                }

                var index = node.Indexes[i];
                var a = node.A[i];
                var b = node.B[i];
                var given = made == Status.Ok ? Give(instance, node, child, kind, index, a, b) : made;
                if (given != Status.Ok)
                    Debug.Print("could not give " + driver.Name + " a resource of node " + node.Id + ": " + ((ulong)given).ToString());
            }

            // Its Log writer and Config section (#60), minted once per driver, as Service resources 3 and 4.
            var own = MintLogAndConfig(driver);
            GiveOwn(instance, node, own.Writer, 3);
            GiveOwn(instance, node, own.Section, 4);

            // The subsystems its manifest says it feeds (#55): children of Device's badged capabilities.
            for (byte service = 0; service < _services.Length; service++)
            {
                var feed = service == 0 ? DriverFeeds.Input : service == 1 ? DriverFeeds.Time : DriverFeeds.Console;
                if ((driver.Feeds & feed) == 0 || !_services[service].IsValid)
                    continue;
                var copy = new Capability(_services[service].Handle).Duplicate(Rights.Send | Rights.Transfer, out var copied);
                var index = service;
                var given = copied == Status.Ok ? Give(instance, node, copy, ResourceKind.Service, index, 0, 0) : copied;
                if (given != Status.Ok)
                    Debug.Print("could not give " + driver.Name + " a subsystem capability: " + ((ulong)given).ToString());
            }

            s_lock.Enter();
            node.Instance = instance;
            instance.IdleSince = 0;
            s_lock.Exit();
            var status = Guarded(instance, "AddDevice", () => instance.Control.AddDevice(node.Id, key));
            if (status == Status.Ok)
            {
                Debug.Print("" + driver.Name + " added node " + node.Id + " (" + key + ")");
                return;
            }

            Debug.Print("" + driver.Name + " refused node " + node.Id + ": " + ((ulong)status).ToString());
            TakeBack(node);
            driver.RefusedDevice = true;
        }

        // Children first, deepest first; then the driver is told; then what it had is revoked (#57: tell, then revoke, for a
        // surprise too, since a vanished device's registers read all-ones rather than fault).
        private void Remove(Node node, bool surprise)
        {
            RemoveChildren(node, surprise);
            s_lock.Enter();
            node.Removed = true;
            var instance = node.Instance;
            s_lock.Exit();
            if (instance != null)
                Guarded(instance, "RemoveDevice", () => instance.Control.RemoveDevice(node.Id, surprise));
            TakeBack(node);
            // Its carvings close before it leaves the table (#143), so once its name is free the hardware is too.
            for (var i = 0; i < node.Count; i++)
            {
                if (node.Resources[i].IsValid)
                    node.Resources[i].Close();
            }

            s_lock.Enter();
            for (var i = 0; i < MaxNodes; i++)
            {
                if (_nodes[i] == node)
                    _nodes[i] = null;
            }

            if (instance != null && CountNodes(instance) == 0)
                instance.IdleSince = Clock.MonotonicNanoseconds;
            s_lock.Exit();

            Debug.Print("removed node " + node.Id + (surprise ? " by surprise" : string.Empty));
        }

        // The nodes a bus driver reported under `node`, deepest first: they go with it, and a restarted bus reports them again.
        private void RemoveChildren(Node node, bool surprise)
        {
            s_lock.Enter();
            var count = 0;
            var children = new Node[MaxNodes];
            for (var i = 0; i < MaxNodes; i++)
            {
                if (_nodes[i] != null && _nodes[i].Parent == node.Id && _nodes[i].ReportedByDriver)
                    children[count++] = _nodes[i];
            }

            s_lock.Exit();
            for (var i = 0; i < count; i++)
                Remove(children[i], surprise);
        }

        // Every child of the node's resources goes from every table, and its published endpoint closes; the node stays.
        private void TakeBack(Node node)
        {
            RemoveChildren(node, surprise: false);
            Silence(node);
            for (var i = 0; i < node.Count; i++)
            {
                if (node.Resources[i].IsValid)
                    node.Resources[i].Revoke();
            }

            s_lock.Enter();
            var published = node.Published;
            var follower = published.IsValid && node.Instance != null ? node.Instance.Driver.ClientRole : 0;
            node.Published = default;
            node.Leaving = Leaving.No;
            TellWatcher(follower);
            node.Instance = null;
            s_lock.Exit();
            if (published.IsValid)
                published.Close();
        }

        // A PCI function whose driver went may still hold its wired line, and nobody is left to serve it: the others on the line
        // would be interrupted without end (#65). It may still be moving data too (#70), into DMA memory that the revocation frees
        // and somebody else then gets.
        private static void Silence(Node node)
        {
            var line = false;
            for (var i = 0; i < node.Count; i++)
                line |= node.Kinds[i] == ResourceKind.Irq;
            ForConfiguration(node, function =>
            {
                function.Disable(PciCommand.BusMaster);
                if (line)
                    function.Enable(PciCommand.InterruptDisable);
            });
        }

        private static void ForConfiguration(Node node, Action<PciConfig> action)
        {
            for (var i = 0; i < node.Count; i++)
            {
                if (node.Kinds[i] != ResourceKind.PciConfig || !node.Resources[i].IsValid)
                    continue;
                var page = node.Resources[i].Duplicate(Rights.Read | Rights.Write, out var status);
                if (status != Status.Ok || MmioRegisterBlock.Map(new MmioRegion(page.Handle), out var space) != Status.Ok)
                    continue;
                var function = new PciConfig(space);
                if (!function.IsGone)
                    action(function);

                space.Close();
            }
        }

        // The driver's instance, started through Process with no hardware capabilities if it is not running; for one that has an instance for
        // each device (#76), one without any.
        private Instance EnsureRunning(IndexedDriver driver)
        {
            s_lock.Enter();
            var running = RunningInstance(driver, isFree: driver.IsPerDevice);
            var slot = running == null ? Free(_instances) : -1;
            var number = running == null ? ++_nextInstance & InstanceMask : 0;
            s_lock.Exit();
            if (running != null)
                return running;
            if (slot < 0)
                return null;

            // The driver holds the control endpoint's only Receive capability, so its end closes the endpoint and fails any
            // call Device is making on it (PeerDied) instead of leaving the worker waiting for a receiver. A call to Process
            // sends a copy, so Device's own capabilities close here (#141).
            var created = Endpoint.Create(out var status);
            var driverSide = status == Status.Ok ? created.Duplicate(Rights.Receive | Rights.Transfer, out status) : default;
            var control = status == Status.Ok ? created.Duplicate(Rights.Send, out status) : default;
            if (created.IsValid)
                created.Close();
            var hasMany = (driver.ClientRole != 0 || driver.Kind == DriverKind.Bus || driver.IsOfUsb) && !driver.IsPerDevice;
            var isOfVolume = driver.Kind == DriverKind.FileSystem && driver.IsPerDevice;
            var toDevice = status == Status.Ok ? _self.ForSending(DriverBadge | number, out status) : default;
            ulong spawn = 0;
            if (status == Status.Ok)
            {
                var memory = isOfVolume ? VolumeDriverMemoryBytes
                    : driver.Kind == DriverKind.Bus || driver.ClientRole == ServiceRoles.Network ? BufferDriverMemoryBytes
                    : driver.ProvidesByteStreams ? StreamDriverMemoryBytes : hasMany ? ManyDevicesMemoryBytes : DriverMemoryBytes;
                var guaranteed = isOfVolume ? VolumeDriverGuaranteed : memory == BufferDriverMemoryBytes || memory == StreamDriverMemoryBytes ? BufferDriverGuaranteed : DriverGuaranteed;
                var threads = hasMany ? ManyDevicesThreads : DriverThreads;
                var capabilities = hasMany ? ManyDevicesCapabilities : isOfVolume ? VolumeDriverCapabilities : DriverCapabilities;
                if (driver.IsBoot)
                {
                    status = _process.Prepare(driver.Elf, string.Empty, memory, guaranteed, threads, capabilities, DriverCpuWeight, SubsystemNote.Native, out spawn);
                }
                else
                {
                    // What was checked, from memory (#80): the disk may say something else by now.
                    var program = _archives[driver.Name].CopyArchive(out status);
                    if (status == Status.Ok)
                        status = _process.PrepareInstalled(program, driver.Elf, string.Empty, memory, guaranteed, threads, capabilities, DriverCpuWeight, SubsystemNote.Native, out spawn);
                    if (status != Status.Ok && program.IsValid)
                        program.Close();                    // a call that failed may have left it here
                }
            }

            if (status == Status.Ok)
                status = _process.Grant(spawn, new Capability(driverSide.Handle), Rights.Receive);
            if (status == Status.Ok)
                status = _process.Grant(spawn, new Capability(toDevice.Handle), Rights.Send);
            var ended = status == Status.Ok ? Notification.Create(out status) : default;
            var signaller = status == Status.Ok ? ended.ForSignalling(out status) : default;
            ulong process = 0;
            if (status == Status.Ok)
                status = _process.Run(spawn, signaller, out process);
            if (driverSide.IsValid)
                driverSide.Close();
            if (toDevice.IsValid)
                toDevice.Close();
            if (signaller.IsValid)
                signaller.Close();
            if (status != Status.Ok)
            {
                if (spawn != 0)
                    _process.Kill(spawn);
                Debug.Print("could not start " + driver.Name + ": " + ((ulong)status).ToString());
                if (control.IsValid)
                    control.Close();
                return null;
            }

            var instance = new Instance(driver, number, process, ended, control) { IdleSince = Clock.MonotonicNanoseconds };
            s_lock.Enter();
            _instances[slot] = instance;
            s_lock.Exit();
            Thread.Start(() => Watch(instance));
            status = Guarded(instance, "Start", () => instance.Control.Start());
            Debug.Print("started " + driver.Name + " " + driver.Version + (status == Status.Ok ? string.Empty : " (Start failed)"));
            _log?.Audit("loaded driver " + driver.Name + " " + driver.Version);
            return instance;
        }

        // A call into a driver, on a thread of its own, waited for at most CallTimeout: a driver that does not answer (hung, or
        // dying but not yet reaped) cannot stall the worker (plan §8.2: no thread waits for ever). A late driver is ended; its
        // call then fails with the endpoint and the thread finishes. TimedOut when it did not answer in time.
        private Status Guarded(Instance instance, string what, System.Func<Status> call)
        {
            var done = Notification.Create(out var made);
            if (made != Status.Ok)
                return call();
            var outcome = new Outcome();
            Thread.Start(() =>
            {
                outcome.Status = call();
                done.Signal(DoneBit);
            });
            if (done.Wait(CallTimeoutNanoseconds, out _) == Status.Ok)
            {
                done.Close();
                return outcome.Status;
            }

            // The thread still holds the notification: it is left to it rather than closed under it.
            Debug.Print("" + instance.Driver.Name + " did not answer " + what + " in time; ending it");
            _process.Kill(instance.Process);
            return Status.TimedOut;
        }

        private sealed class Outcome
        {
            public Status Status { get; set; } = Status.TimedOut;
        }

        // An instance's watcher: when its process ends without Device asking, the worker restarts it.
        private void Watch(Instance instance)
        {
            ulong bits;
            Status status;
            do
            {
                status = instance.Ended.Wait(out bits);
            }
            while (status == Status.Ok && (bits & EndedBit) == 0);
            // How it ended, for the crash report (#60), read before anything else asks Process about it.
            if (!instance.Stopping && _process.ExitRecord(instance.Process, out var end, out var trap, out var pc, out var address) == Status.Ok)
                instance.Fault = end == 2 ? trap + " at pc 0x" + Hex(pc) + (address != 0 ? ", address 0x" + Hex(address) : string.Empty)
                    : end == 3 ? "killed" : "exited";
            s_lock.Enter();
            instance.HasEnded = true;
            var crashed = !instance.Stopping;
            if (crashed)
                Queue(WorkKind.Restart, null, null, instance);
            s_lock.Exit();
        }

        private void Unload(IndexedDriver driver)
        {
            while (true)
            {
                s_lock.Enter();
                var instance = RunningInstance(driver);
                s_lock.Exit();
                if (instance == null)
                    return;
                Unload(instance);
            }
        }

        private void Unload(Instance instance)
        {
            s_lock.Enter();
            instance.Stopping = true;
            s_lock.Exit();
            foreach (var node in NodesOf(instance))
            {
                Guarded(instance, "RemoveDevice", () => instance.Control.RemoveDevice(node.Id, false));
                TakeBack(node);
            }

            // A driver that already ended (it touched hardware it was just denied, or crashed) has nothing to stop.
            if (!instance.HasEnded)
                Guarded(instance, "Stop", () => instance.Control.Stop());
            End(instance);
            Debug.Print("unloaded " + instance.Driver.Name);
        }

        // A driver from the disk (#80), new or in another version. Only here does the index change once Device is up.
        private void Index(IndexedDriver driver, ProgramArchive archive, bool reload)
        {
            s_lock.Enter();
            var known = _index.Find(driver.Name);
            var isTaken = (known == null || !known.IsBoot) && _index.Put(driver);
            var isRunning = isTaken && RunningInstance(driver) != null;
            s_lock.Exit();
            if (!isTaken)
            {
                archive.Close();
                Debug.Print("no room for the driver " + driver.Name);
                return;
            }

            if (_archives.TryGetValue(driver.Name, out var before))
                before.Close();
            _archives[driver.Name] = archive;
            foreach (var own in _own)
            {
                // It may have other settings.
                if (own.Name != driver.Name || !own.Section.IsValid)
                    continue;
                own.Section.Close();
                own.Section = default;
            }

            Debug.Print("indexed " + driver.Name + " " + driver.Version + " from the disk");
            var log = _log;
            if (log != null)
                Thread.Start(() => log.Audit("indexed driver " + driver.Name + " " + driver.Version + " from the disk"));
            if (reload && isRunning)
            {
                Reload(driver);
                return;
            }

            // Whatever the firmware or an earlier Device left going in them stops first, in all of them (#169).
            var waiting = UndrivenFor(driver);
            foreach (var node in waiting)
                ForConfiguration(node, function => function.Disable(PciCommand.BusMaster));
            foreach (var node in waiting)
                Bind(node);
        }

        // The driver of that name by now.
        private IndexedDriver Current(IndexedDriver driver) => _index.Find(driver.Name) ?? driver;

        private void Reload(IndexedDriver named)
        {
            var driver = Current(named);
            Unload(driver);
            driver.RefusedDevice = false;
            EnsureRunning(driver);
            // What the old instance had, and what it refused (#153): a refusal may have been about a subsystem that was away.
            foreach (var node in UndrivenFor(driver))
                Bind(node);
            Debug.Print("reloaded " + driver.Name);
        }

        // The committed nodes nothing drives and `driver` is the best match for.
        private Node[] UndrivenFor(IndexedDriver driver)
        {
            var found = new Node[MaxNodes];
            var count = 0;
            s_lock.Enter();
            for (var i = 0; i < MaxNodes; i++)
            {
                var node = _nodes[i];
                if (node != null && node.Committed && !node.Removed && node.Instance == null && _index.Best(node.Keys, out _) == driver)
                    found[count++] = node;
            }

            s_lock.Exit();
            var nodes = new Node[count];
            for (var i = 0; i < count; i++)
                nodes[i] = found[i];
            return nodes;
        }

        // A crashed instance: what it held is revoked; it starts again after a back-off and gets its devices back, unless it
        // crashed too often.
        private void Restart(Instance instance)
        {
            var nodes = NodesOf(instance);
            foreach (var node in nodes)
                TakeBack(node);
            End(instance);
            if (!instance.Restarts.ShouldRestart(Clock.MonotonicNanoseconds, out var delay, out var crashes))
            {
                Debug.Print("" + instance.Driver.Name + " crashed " + crashes + " times in a minute; not restarting it");
                return;
            }

            Debug.Print("" + instance.Driver.Name + " ended unexpectedly; restarting it");
            // From a thread of its own: Device's worker must never wait on Log.
            var log = _log;
            var name = instance.Driver.Name;
            var fault = instance.Fault ?? "ended";
            if (log != null)
                Thread.Start(() => log.CrashReport("driver." + name, fault));
            Thread.Sleep(delay);
            var next = EnsureRunning(Current(instance.Driver));
            if (next == null)
                return;
            next.Restarts = instance.Restarts;
            foreach (var node in nodes)
                Bind(node);
        }

        // The instance's process ends (if it has not), its slot frees and its control endpoint closes.
        private void End(Instance instance)
        {
            instance.Stopping = true;
            instance.ControlEndpoint.Close();
            if (!instance.HasEnded)
            {
                _process.Kill(instance.Process);
                var deadline = Clock.MonotonicNanoseconds + StopWaitNanoseconds;
                while (!instance.HasEnded && Clock.MonotonicNanoseconds < deadline)
                    Thread.Sleep(10);
            }

            _process.ExitStatus(instance.Process, out _);
            s_lock.Enter();
            for (var i = 0; i < MaxInstances; i++)
            {
                if (_instances[i] == instance)
                    _instances[i] = null;
            }

            s_lock.Exit();
            instance.Ended.Close();
        }

        private Node[] NodesOf(Instance instance)
        {
            s_lock.Enter();
            var count = 0;
            for (var i = 0; i < MaxNodes; i++)
            {
                if (_nodes[i] != null && _nodes[i].Instance == instance)
                    count++;
            }

            var nodes = new Node[count];
            count = 0;
            for (var i = 0; i < MaxNodes; i++)
            {
                if (_nodes[i] != null && _nodes[i].Instance == instance)
                    nodes[count++] = _nodes[i];
            }

            s_lock.Exit();
            return nodes;
        }

        // Under the lock.
        private Instance RunningInstance(IndexedDriver driver, bool isFree = false)
        {
            for (var i = 0; i < MaxInstances; i++)
            {
                if (_instances[i] != null && _instances[i].Driver.Name == driver.Name && !_instances[i].Stopping
                    && (!isFree || (!_instances[i].HasEnded && CountNodes(_instances[i]) == 0)))
                    return _instances[i];
            }

            return null;
        }

        // Under the lock: the node `id` names, if the caller (a bus) made it.
        private Node OwnedNode(ulong id)
        {
            for (var i = 0; i < MaxNodes; i++)
            {
                if (_nodes[i] != null && _nodes[i].Id == id && _nodes[i].Owner == IpcServer.CallerBadge)
                    return _nodes[i];
            }

            return null;
        }

        // Under the lock.
        private Status Queue(WorkKind kind, Node node, IndexedDriver driver, Instance instance = null) => Queue(new Work(kind, node, driver, instance));

        // Under the lock.
        private Status Queue(Work work)
        {
            if (_workCount == MaxWork)
                return Status.QuotaExceeded;
            _work[(_workHead + _workCount) % MaxWork] = work;
            _workCount++;
            _workReady.Signal(WorkBit);
            return Status.Ok;
        }

        private bool TryDequeue(out Work work)
        {
            s_lock.Enter();
            work = _workCount == 0 ? null : _work[_workHead];
            if (work != null)
            {
                _work[_workHead] = null;
                _workHead = (_workHead + 1) % MaxWork;
                _workCount--;
            }

            s_lock.Exit();
            return work != null;
        }

        // Under the lock: a free slot, or -1.
        private static int Free(Node[] slots)
        {
            for (var i = 0; i < slots.Length; i++)
            {
                if (slots[i] == null)
                    return i;
            }

            return -1;
        }

        private static int Free(Instance[] slots)
        {
            for (var i = 0; i < slots.Length; i++)
            {
                if (slots[i] == null)
                    return i;
            }

            return -1;
        }

        // What a driver may be given: registers and configuration space with Mmio, ports with IoPorts, lines with Irq, and
        // the grant (DMA memory and MSIs) with Dma or Irq.
        // A bus driver also gets its node's bus range and who deals with its slots, and any driver the firmware data of a node Device made (#52, #55).
        private static bool Allowed(IndexedDriver driver, ResourceKind kind) => kind switch
        {
            ResourceKind.Mmio or ResourceKind.PciConfig => (driver.Allowed & DriverResources.Mmio) != 0,
            ResourceKind.IoPorts => (driver.Allowed & DriverResources.IoPorts) != 0,
            ResourceKind.Irq => (driver.Allowed & DriverResources.Irq) != 0,
            ResourceKind.Grant => (driver.Allowed & (DriverResources.Dma | DriverResources.Irq)) != 0,
            ResourceKind.BusRange or ResourceKind.NativeHotPlug => driver.Kind == DriverKind.Bus,
            ResourceKind.NetworkAddress => driver.Kind == DriverKind.Bus || driver.ProvidesNetDevices,
            ResourceKind.FirmwareObjects => (driver.Allowed & DriverResources.Firmware) != 0,
            ResourceKind.Volume => driver.Kind == DriverKind.FileSystem,
            ResourceKind.UsbInterface => true,     // the match chose the driver, and it reaches nothing else
            ResourceKind.Firmware => true,         // only nodes Device makes itself carry one: Carve refuses the kind
            _ => false,
        };

        // A display's driver lends the framebuffer to Display, and takes it back for the next one (#94).
        private const Rights ForHandingOn = Rights.Duplicate | Rights.Revoke;

        private static Rights RightsFor(ResourceKind kind) => kind switch
        {
            ResourceKind.Irq => Rights.Bind | Rights.Transfer,
            ResourceKind.Grant => Rights.Manage | Rights.Transfer,
            ResourceKind.Firmware => Rights.Read | Rights.Transfer,
            ResourceKind.FirmwareObjects or ResourceKind.Volume or ResourceKind.UsbInterface => Rights.Send | Rights.Transfer,
            _ => Rights.Read | Rights.Write | Rights.Transfer,
        };

        private static string[] SplitLines(string text)
        {
            var count = 0;
            var start = 0;
            for (var i = 0; i <= text.Length; i++)
            {
                if (i == text.Length || text[i] == '\n')
                {
                    if (i > start)
                        count++;
                    start = i + 1;
                }
            }

            var lines = new string[count];
            count = 0;
            start = 0;
            for (var i = 0; i <= text.Length; i++)
            {
                if (i == text.Length || text[i] == '\n')
                {
                    if (i > start)
                        lines[count++] = text.Substring(start, i - start);
                    start = i + 1;
                }
            }

            return lines;
        }

        private enum WorkKind
        {
            Bind,
            Remove,
            SurpriseRemove,
            Load,
            Unload,
            Reload,
            Restart,
            Index,
            Notify,
            CheckSlot,
            EjectSlot,
            Ejected,
            Sleep,
        }

        private sealed class Work
        {
            public Work(WorkKind kind, Node node, IndexedDriver driver, Instance instance)
            {
                Kind = kind;
                Node = node;
                Driver = driver ?? instance?.Driver;
                Instance = instance;
            }

            public WorkKind Kind { get; }

            public Node Node { get; }

            public IndexedDriver Driver { get; }

            public Instance Instance { get; }

            /// <summary>For the firmware's events (#66): the slot, and the value notified, or how often the slot was looked at.</summary>
            public uint Bus { get; set; }

            public uint Slot { get; set; }

            public uint Value { get; set; }

            /// <summary>For a driver from the disk (#80): what it is loaded from.</summary>
            public ProgramArchive Archive { get; set; }

            /// <summary>Who waits for it; not valid when nobody does.</summary>
            public Notification Done { get; set; }

            /// <summary>An ejection's (#72): until when Storage may take to let go.</summary>
            public ulong Deadline { get; set; }
        }

        /// <summary>Whether a disk is to be taken out (#72), and what Storage said.</summary>
        private enum Leaving
        {
            No,
            Asked,
            Released,
            Refused,
        }

        // A driver's running instance: its process, the notification Process signals at its end, and its control endpoint.
        private sealed class Instance
        {
            public Instance(IndexedDriver driver, ulong number, ulong process, Notification ended, Endpoint control)
            {
                Driver = driver;
                Number = number;
                Process = process;
                Ended = ended;
                ControlEndpoint = control;
                Control = new DriverControlProxy(control);
                Restarts = driver.IsPerDevice ? new RestartPolicy() : driver.Restarts;
            }

            public IndexedDriver Driver { get; }

            /// <summary>The low bits of the badge on its capability to Device.</summary>
            public ulong Number { get; }

            public ulong Process { get; }

            public Notification Ended { get; }

            public Endpoint ControlEndpoint { get; }

            public DriverControlProxy Control { get; }

            /// <summary>Its driver's, or for an instance of one device its own (#76), so that one device's crashes stop no other from coming back.</summary>
            public RestartPolicy Restarts { get; set; }

            /// <summary>Device is ending it: its end is not a crash.</summary>
            public bool Stopping { get; set; }

            /// <summary>How it ended when it crashed (#60), for the crash report.</summary>
            public string Fault { get; set; }

            /// <summary>When it was last left with no devices (#57), on the monotonic clock; 0 while it has one.</summary>
            public ulong IdleSince { get; set; }

            public bool HasEnded { get; set; }
        }

        /// <summary>Where a PCI device's interrupt pin arrives (#65).</summary>
        private sealed class Route
        {
            public Route(uint source, uint line, bool isLevel, bool isActiveLow)
            {
                Source = source;
                Line = line;
                IsLevel = isLevel;
                IsActiveLow = isActiveLow;
            }

            public uint Source { get; }

            public uint Line { get; }

            public bool IsLevel { get; }

            public bool IsActiveLow { get; }
        }

        private sealed class Node
        {
            private const int MaxResources = 16;

            public Node(ulong id, ulong owner, string[] keys, ulong parent)
            {
                Id = id;
                Owner = owner;
                Keys = keys;
                Parent = parent;
            }

            public ulong Id { get; }

            public ulong Owner { get; }

            public string[] Keys { get; }

            public ulong Parent { get; }

            /// <summary>A PCI host bridge's interrupt routes (#65).</summary>
            public System.Collections.Generic.List<Route> Routes { get; } = new System.Collections.Generic.List<Route>();

            public Capability[] Resources { get; } = new Capability[MaxResources];

            public ResourceKind[] Kinds { get; } = new ResourceKind[MaxResources];

            public byte[] Indexes { get; } = new byte[MaxResources];

            /// <summary>Each resource's description (#52): a physical base and length, a first port and count, or a bus range.</summary>
            public ulong[] A { get; } = new ulong[MaxResources];

            public ulong[] B { get; } = new ulong[MaxResources];

            /// <summary>What else <c>DescribeResource</c> said of it, to carve it again.</summary>
            public ulong[] C { get; } = new ulong[MaxResources];

            /// <summary>Reported by a bus driver (#52): removed with its parent, and when its parent's driver is taken back.</summary>
            public bool ReportedByDriver { get; set; }

            public int Count { get; private set; }

            public bool Committed { get; set; }

            public bool Removed { get; set; }

            public Instance Instance { get; set; }

            public Endpoint Published { get; set; }

            public Leaving Leaving { get; set; }

            /// <summary>When it was published last (#71), which tells one publication from the next.</summary>
            public ulong Publication { get; set; }

            /// <summary><c>&lt;driver&gt;.&lt;n&gt;</c> once first published; kept across restarts and reloads.</summary>
            public string Name { get; set; } = string.Empty;

            public bool Add(Capability resource, ResourceKind kind, byte index, ulong a, ulong b, ulong c = 0)
            {
                if (Count == MaxResources)
                    return false;
                Resources[Count] = resource;
                Kinds[Count] = kind;
                Indexes[Count] = index;
                A[Count] = a;
                B[Count] = b;
                C[Count] = c;
                Count++;
                return true;
            }

            /// <summary>The first resource of <paramref name="kind"/>'s description, released or not.</summary>
            public bool TryDescription(ResourceKind kind, out ulong a, out ulong b)
            {
                for (var i = 0; i < Count; i++)
                {
                    if (Kinds[i] == kind)
                    {
                        a = A[i];
                        b = B[i];
                        return true;
                    }
                }

                a = b = 0;
                return false;
            }
        }
    }
}
