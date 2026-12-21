using DotKernel.Abi;
using DotKernel.Drivers;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.Processes;
using DotKernel.User.Runtime;

namespace DotKernel.DeviceSubsystem
{
    /// <summary>
    /// <see cref="IDeviceManager"/> (#51, plan §8.1). Bus drivers report nodes; a committed node goes to the worker thread,
    /// which binds it to the best indexed driver: the driver's one instance is started through Process if it is not
    /// running (control endpoint and a badged Device capability only), then given a child of each of the node's resources
    /// its manifest allows, then <c>AddDevice</c>. Every call into a driver runs on the worker, never on the IPC thread,
    /// because a driver calls back (Publish) while Device waits on it. Removing a node revokes what its driver was given.
    /// A driver whose process dies is restarted with back-off and gets its devices back with fresh capabilities.
    /// </summary>
    internal sealed class DeviceService : IDeviceManager
    {
        private const int MaxNodes = 64;
        private const int MaxInstances = 16;
        private const int MaxWork = 64;
        private const int MaxCrashes = 5;
        private const ulong CrashWindow = 60_000_000_000;
        private const ulong FirstBackoffMilliseconds = 100;
        private const ulong MaxBackoffMilliseconds = 5000;
        private const ulong StopWaitNanoseconds = 3_000_000_000;
        private const ulong DriverBadge = 1UL << 50;
        private const ulong InstanceMask = 0xFFFF;
        private const ulong EndedBit = 1;
        private const ulong WorkBit = 1;
        private const Rights EndpointRights = Rights.Send | Rights.Duplicate | Rights.Transfer;

        private static Lock s_lock;

        private DriverIndex _index = new DriverIndex();
        private bool _indexed;
        private readonly ProcessServiceProxy _process;
        private readonly Endpoint _self;
        private readonly Node[] _nodes = new Node[MaxNodes];
        private readonly Instance[] _instances = new Instance[MaxInstances];
        private readonly Work[] _work = new Work[MaxWork];
        private readonly Notification _workReady;
        private int _workHead;
        private int _workCount;
        private ulong _nextNode;
        private ulong _nextInstance;
        private ulong _nextSession;

        public DeviceService(ProcessServiceProxy process, Endpoint self, Notification workReady)
        {
            _process = process;
            _self = self;
            _workReady = workReady;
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
            var status = found == null || found.Committed ? Status.InvalidArgument : found.Add(resource, kind, index) ? Status.Ok : Status.QuotaExceeded;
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

        public Status RemoveNode(ulong node)
        {
            s_lock.Enter();
            var found = OwnedNode(node);
            var status = found == null ? Status.InvalidArgument : Queue(WorkKind.Remove, found, null);
            s_lock.Exit();
            return status;
        }

        public Status List(uint index, out string driver, out string version, out bool running, out uint devices)
        {
            driver = version = string.Empty;
            running = false;
            devices = 0;
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin))
                return Status.MissingRights;
            if (index >= _index.Count)
                return Status.NotFound;
            var entry = _index.At((int)index);
            driver = entry.Name;
            version = entry.Version;
            s_lock.Enter();
            var instance = RunningInstance(entry);
            running = instance != null;
            for (var i = 0; instance != null && i < MaxNodes; i++)
            {
                if (_nodes[i] != null && _nodes[i].Instance == instance)
                    devices++;
            }

            s_lock.Exit();
            return Status.Ok;
        }

        public Status Load(string driver) => Admin(WorkKind.Load, driver);

        public Status Unload(string driver) => Admin(WorkKind.Unload, driver);

        public Status Reload(string driver) => Admin(WorkKind.Reload, driver);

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
                if (found.Name.Length == 0)
                    found.Name = found.Instance.Driver.Name + "." + found.Instance.Driver.NextOrdinal();
            }

            s_lock.Exit();
            if (found == null)
            {
                endpoint.Close();
                return Status.MissingRights;
            }

            if (replaced.IsValid)
                replaced.Close();
            Debug.Print("device: published " + found.Name);
            return Status.Ok;
        }

        public Status OpenSession(string name, out Endpoint session)
        {
            session = default;
            s_lock.Enter();
            Node found = null;
            for (var i = 0; i < MaxNodes; i++)
            {
                if (_nodes[i] != null && _nodes[i].Name == name)
                    found = _nodes[i];
            }

            var status = found == null ? Status.NotFound : !found.Published.IsValid ? Status.WouldBlock : Status.Ok;
            if (status == Status.Ok)
                session = found.Published.ForSending(++_nextSession, out status);
            s_lock.Exit();

            // The reply gives the caller a copy; Device's own goes once the reply has (.learnings: minted for a reply).
            if (status == Status.Ok)
                IpcServer.ReleaseAfterReply(session.Handle);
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
            var index = Packages.BuildIndex(archive);
            s_lock.Enter();
            _index = index;
            _indexed = true;
            s_lock.Exit();
            Debug.Print("device: " + index.Count + " drivers indexed");
            return Status.Ok;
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

        private Status Admin(WorkKind kind, string driver)
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin))
                return Status.MissingRights;
            var entry = _index.Find(driver);
            if (entry == null)
                return Status.NotFound;
            s_lock.Enter();
            var status = Queue(kind, null, entry);
            s_lock.Exit();
            return status;
        }

        // The worker: every call into a driver happens here, one piece of work at a time.
        private void Worker()
        {
            while (_workReady.Wait(out _) == Status.Ok)
            {
                while (TryDequeue(out var work))
                {
                    switch (work.Kind)
                    {
                        case WorkKind.Bind:
                            Bind(work.Node);
                            break;
                        case WorkKind.Remove:
                            Remove(work.Node);
                            break;
                        case WorkKind.Load:
                            EnsureRunning(work.Driver);
                            break;
                        case WorkKind.Unload:
                            Unload(work.Driver, keepWanted: false);
                            break;
                        case WorkKind.Reload:
                            Reload(work.Driver);
                            break;
                        case WorkKind.Restart:
                            Restart(work.Instance);
                            break;
                    }
                }
            }
        }

        private void Bind(Node node)
        {
            if (node.Instance != null || node.Removed)
                return;
            var driver = _index.Best(node.Keys, out var key);
            if (driver == null)
            {
                Debug.Print("device: no driver for node " + node.Id + " (" + node.Keys[0] + ")");
                return;
            }

            var instance = EnsureRunning(driver);
            if (instance == null)
                return;
            for (var i = 0; i < node.Count; i++)
            {
                var kind = node.Kinds[i];
                if (!Allowed(driver.Allowed, kind))
                    continue;
                var child = node.Resources[i].Duplicate(RightsFor(kind), out var made);
                var given = made == Status.Ok ? instance.Control.GiveResource(node.Id, child, kind, node.Indexes[i]) : made;
                if (given != Status.Ok)
                    Debug.Print("device: could not give " + driver.Name + " a resource of node " + node.Id + ": " + ((ulong)given).ToString());
            }

            s_lock.Enter();
            node.Instance = instance;
            s_lock.Exit();
            var status = instance.Control.AddDevice(node.Id, key);
            if (status == Status.Ok)
            {
                Debug.Print("device: " + driver.Name + " added node " + node.Id + " (" + key + ")");
                return;
            }

            Debug.Print("device: " + driver.Name + " refused node " + node.Id + ": " + ((ulong)status).ToString());
            TakeBack(node);
        }

        private void Remove(Node node)
        {
            s_lock.Enter();
            node.Removed = true;
            var instance = node.Instance;
            s_lock.Exit();
            if (instance != null)
                instance.Control.RemoveDevice(node.Id);
            TakeBack(node);
            s_lock.Enter();
            for (var i = 0; i < MaxNodes; i++)
            {
                if (_nodes[i] == node)
                    _nodes[i] = null;
            }

            s_lock.Exit();
            for (var i = 0; i < node.Count; i++)
                node.Resources[i].Close();
            Debug.Print("device: removed node " + node.Id);
        }

        // Every child of the node's resources goes from every table, and its published endpoint closes; the node stays.
        private void TakeBack(Node node)
        {
            for (var i = 0; i < node.Count; i++)
                node.Resources[i].Revoke();
            s_lock.Enter();
            var published = node.Published;
            node.Published = default;
            node.Instance = null;
            s_lock.Exit();
            if (published.IsValid)
                published.Close();
        }

        // The driver's one instance, started through Process with no hardware capabilities if it is not running.
        private Instance EnsureRunning(IndexedDriver driver)
        {
            s_lock.Enter();
            var running = RunningInstance(driver);
            var slot = running == null ? Free(_instances) : -1;
            var number = running == null ? ++_nextInstance & InstanceMask : 0;
            s_lock.Exit();
            if (running != null)
                return running;
            if (slot < 0)
                return null;

            // The driver holds the control endpoint's only Receive capability, so its end closes the endpoint and fails any
            // call Device is making on it (PeerDied) instead of leaving the worker waiting for a receiver.
            var created = Endpoint.Create(out var status);
            var driverSide = status == Status.Ok ? created.Duplicate(Rights.Receive | Rights.Transfer, out status) : default;
            var control = status == Status.Ok ? created.Duplicate(Rights.Send, out status) : default;
            if (created.IsValid)
                created.Close();
            var toDevice = status == Status.Ok ? _self.ForSending(DriverBadge | number, out status) : default;
            ulong spawn = 0;
            if (status == Status.Ok)
                status = _process.Prepare(driver.Elf, string.Empty, 0, 0, 0, 0, SubsystemNote.Native, out spawn);
            if (status == Status.Ok)
                status = _process.Grant(spawn, new Capability(driverSide.Handle), Rights.Receive);
            if (status == Status.Ok)
                status = _process.Grant(spawn, new Capability(toDevice.Handle), Rights.Send);
            var ended = status == Status.Ok ? Notification.Create(out status) : default;
            var signaller = status == Status.Ok ? ended.ForSignalling(out status) : default;
            ulong process = 0;
            if (status == Status.Ok)
                status = _process.Run(spawn, signaller, out process);
            if (status != Status.Ok)
            {
                if (spawn != 0)
                    _process.Kill(spawn);
                Debug.Print("device: could not start " + driver.Name + ": " + ((ulong)status).ToString());
                if (control.IsValid)
                    control.Close();
                return null;
            }

            var instance = new Instance(driver, number, process, ended, control);
            s_lock.Enter();
            _instances[slot] = instance;
            s_lock.Exit();
            Thread.Start(() => Watch(instance));
            status = instance.Control.Start();
            Debug.Print("device: started " + driver.Name + " " + driver.Version + (status == Status.Ok ? string.Empty : " (Start failed)"));
            return instance;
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
            s_lock.Enter();
            instance.HasEnded = true;
            var crashed = !instance.Stopping;
            if (crashed)
                Queue(WorkKind.Restart, null, null, instance);
            s_lock.Exit();
        }

        private void Unload(IndexedDriver driver, bool keepWanted)
        {
            s_lock.Enter();
            var instance = RunningInstance(driver);
            if (instance != null)
                instance.Stopping = true;
            s_lock.Exit();
            if (instance == null)
                return;
            foreach (var node in NodesOf(instance))
            {
                instance.Control.RemoveDevice(node.Id);
                TakeBack(node);
            }

            // A driver that already ended (it touched hardware it was just denied, or crashed) has nothing to stop.
            if (!instance.HasEnded)
                instance.Control.Stop();
            End(instance);
            Debug.Print("device: unloaded " + driver.Name);
        }

        private void Reload(IndexedDriver driver)
        {
            s_lock.Enter();
            var instance = RunningInstance(driver);
            s_lock.Exit();
            var nodes = instance == null ? new Node[0] : NodesOf(instance);
            Unload(driver, keepWanted: true);
            EnsureRunning(driver);
            foreach (var node in nodes)
                Bind(node);
            Debug.Print("device: reloaded " + driver.Name);
        }

        // A crashed instance: what it held is revoked; it starts again after a back-off and gets its devices back, unless it
        // crashed too often.
        private void Restart(Instance instance)
        {
            var nodes = NodesOf(instance);
            foreach (var node in nodes)
                TakeBack(node);
            End(instance);
            var now = Clock.MonotonicNanoseconds;
            var crashes = instance.Driver.RecordCrash(now, CrashWindow);
            if (crashes > MaxCrashes)
            {
                Debug.Print("device: " + instance.Driver.Name + " crashed " + crashes + " times in a minute; not restarting it");
                return;
            }

            var backoff = FirstBackoffMilliseconds << (crashes - 1);
            Debug.Print("device: " + instance.Driver.Name + " ended unexpectedly; restarting it");
            Thread.Sleep(backoff < MaxBackoffMilliseconds ? backoff : MaxBackoffMilliseconds);
            if (EnsureRunning(instance.Driver) == null)
                return;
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
        private Instance RunningInstance(IndexedDriver driver)
        {
            for (var i = 0; i < MaxInstances; i++)
            {
                if (_instances[i] != null && _instances[i].Driver == driver && !_instances[i].Stopping)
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
        private Status Queue(WorkKind kind, Node node, IndexedDriver driver, Instance instance = null)
        {
            if (_workCount == MaxWork)
                return Status.QuotaExceeded;
            _work[(_workHead + _workCount) % MaxWork] = new Work(kind, node, driver, instance);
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
        private static bool Allowed(DriverResources allowed, ResourceKind kind) => kind switch
        {
            ResourceKind.Mmio or ResourceKind.PciConfig => (allowed & DriverResources.Mmio) != 0,
            ResourceKind.IoPorts => (allowed & DriverResources.IoPorts) != 0,
            ResourceKind.Irq => (allowed & DriverResources.Irq) != 0,
            ResourceKind.Grant => (allowed & (DriverResources.Dma | DriverResources.Irq)) != 0,
            _ => false,
        };

        private static Rights RightsFor(ResourceKind kind) => kind switch
        {
            ResourceKind.Irq => Rights.Bind | Rights.Transfer,
            ResourceKind.Grant => Rights.Manage | Rights.Transfer,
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
            Load,
            Unload,
            Reload,
            Restart,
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
            }

            public IndexedDriver Driver { get; }

            /// <summary>The low bits of the badge on its capability to Device.</summary>
            public ulong Number { get; }

            public ulong Process { get; }

            public Notification Ended { get; }

            public Endpoint ControlEndpoint { get; }

            public DriverControlProxy Control { get; }

            /// <summary>Device is ending it: its end is not a crash.</summary>
            public bool Stopping { get; set; }

            public bool HasEnded { get; set; }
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

            public Capability[] Resources { get; } = new Capability[MaxResources];

            public ResourceKind[] Kinds { get; } = new ResourceKind[MaxResources];

            public byte[] Indexes { get; } = new byte[MaxResources];

            public int Count { get; private set; }

            public bool Committed { get; set; }

            public bool Removed { get; set; }

            public Instance Instance { get; set; }

            public Endpoint Published { get; set; }

            /// <summary><c>&lt;driver&gt;.&lt;n&gt;</c> once first published; kept across restarts and reloads.</summary>
            public string Name { get; set; } = string.Empty;

            public bool Add(Capability resource, ResourceKind kind, byte index)
            {
                if (Count == MaxResources)
                    return false;
                Resources[Count] = resource;
                Kinds[Count] = kind;
                Indexes[Count] = index;
                Count++;
                return true;
            }
        }
    }
}
