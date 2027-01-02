using System;
using System.Collections.Generic;
using System.Threading;
using DotOS.Abi;
using DotOS.Api;
using DotOS.Crypto;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Name;
using DotOS.Tls;
using DotOS.User.Runtime;

namespace DotOS.Sdk.Testing
{
    /// <summary>
    /// An app's surroundings in a host test (#126): <see cref="Start"/> serves the Name subsystem, over its real registry, and
    /// the Native API in-process, and makes the calling test an app of the given name, so <see cref="Names"/> and
    /// <see cref="NativeApi"/> work as they do in the system. Each test's app is its own: tests running at once do not see
    /// each other's names.
    /// </summary>
    public sealed class HostApi : IDisposable
    {
        private const ulong FirstBadge = 1UL << 32;     // as ApiNative and Name give apps

        private readonly Services _services;
        private readonly AppApi _app;
        private readonly ManualResetEventSlim _mayWork = new(true);
        private readonly EventLoop _loop;
        private ulong _advanced;
        private readonly Endpoint[] _slots = new Endpoint[InitialHandles.SlotCount];

        private HostApi(Services services, string appName)
        {
            _services = services;
            _loop = new EventLoop(() => Clock.MonotonicNanoseconds + _advanced);
            var badge = FirstBadge + (ulong)Interlocked.Increment(ref services.Apps);
            _app = new AppApi(appName);
            _slots[NativeApi.ApiHandle] = HostIpc.Serve(new NativeApiDispatcher(_app), badge);
            _slots[NativeApi.NameHandle] = HostIpc.WithBadge(services.Name, badge);
        }

        /// <summary>Starts the services, with the calling test as app <paramref name="appName"/>.</summary>
        public static HostApi Start(string appName)
        {
            var api = new HostApi(new Services(), appName);
            api.Use();
            return api;
        }

        /// <summary>
        /// Another app of the same system, with an identity of its own: it sees the same names, and cannot replace or remove
        /// this one's. The test goes on as the app it was until it calls <see cref="Use"/> on the other.
        /// </summary>
        public HostApi StartAnother(string appName) => new(_services, appName);

        /// <summary>The calling test, and every task or thread it starts, is this app from now on.</summary>
        public void Use()
        {
            InitialHandles.Use(_slots);
            AppPlatform.Use(_loop, _mayWork);
        }

        /// <summary>
        /// Raises the events for all that happened so far (#218), as <see cref="App.Run"/> does each time that it wakes up, and returns. Then the windows show what is new.
        /// </summary>
        public void RunEvents() => _loop.Turn(ulong.MaxValue);

        /// <summary>
        /// While this is true what the app gives to <see cref="App.RunInBackground"/> does not begin, so that a test can look at the app meanwhile. It begins when this is false
        /// again.
        /// </summary>
        public bool HoldsBackgroundWork
        {
            get => !_mayWork.IsSet;
            set
            {
                if (value)
                    _mayWork.Reset();
                else
                    _mayWork.Set();
            }
        }

        /// <summary>The app's timers find that much time has passed; they run with the next <see cref="RunEvents"/>.</summary>
        public void Advance(ulong nanoseconds) => _advanced += nanoseconds;

        /// <summary>
        /// Gives the app a service its manifest would declare, in its slot (<see cref="NativeApi.TimeHandle"/> or
        /// <see cref="NativeApi.ConsoleHandle"/>); ungranted ones are NotFound.
        /// </summary>
        public void Grant(int slot, Endpoint service)
        {
            if (slot != NativeApi.TimeHandle && slot != NativeApi.ConsoleHandle)
                throw new ArgumentOutOfRangeException(nameof(slot));
            _slots[slot] = service;
        }

        /// <summary>
        /// Gives the app the network (#90), as a manifest with <c>network</c> would: <paramref name="network"/> serves an <see cref="IAppNetwork"/> of the
        /// test's. Without it <see cref="NativeApi.Network"/> gives NotFound.
        /// </summary>
        /// <param name="reaches">What the owner allowed, for <see cref="NetworkAccess.Reaches"/>. What is served has to refuse the rest itself.</param>
        public void GrantNetwork(Endpoint network, AppAccess reaches = AppAccess.Machine | AppAccess.Local | AppAccess.Internet)
        {
            _app.Session = network;
            _app.Reaches = reaches;
        }

        /// <summary>
        /// Gives the app its own directory (#74): <paramref name="files"/> serves an <see cref="IFileSystem"/> of the test's, which refuses changes itself when it plays an app
        /// without <c>data-write</c>. Without it <see cref="NativeApi.Data"/> gives NotFound.
        /// </summary>
        public void GrantFiles(Endpoint files) => _app.OwnFiles = files;

        /// <summary>
        /// Gives the app the directory that apps share (#227), as a manifest with <c>shared-read</c> or <c>shared-write</c> would. Without it
        /// <see cref="NativeApi.SharedData"/> gives NotFound.
        /// </summary>
        /// <param name="allowed">What the owner allowed; with <see cref="FileRights.None"/> they refused.</param>
        public void GrantSharedFiles(Endpoint files, FileRights allowed)
        {
            _app.SharedFiles = files;
            _app.SharedRights = allowed;
        }

        /// <summary>
        /// Gives the app a screen (#95), as a manifest with the service <c>gui</c> would: <paramref name="display"/> serves an <see cref="IAppDisplay"/> of the test's.
        /// Without it <see cref="Window.Open"/> gives NotFound.
        /// </summary>
        public void GrantScreen(Endpoint display) => _app.Screen = display;

        /// <summary>How often the app asked for its session at the screen: once, unless that ended.</summary>
        public int WindowSessions => _app.WindowSessions;

        /// <summary>The screen was started again (#218): the app asks for its windows once more, at the one that <see cref="GrantScreen"/> gave last.</summary>
        public void RestartScreen() => _app.TellReturned();

        /// <summary>Gives the app one of the system's fonts (#96), a TrueType file. Without it <see cref="NativeApi.Font"/> gives NotFound.</summary>
        public void GrantFont(FontKind kind, byte[] file) => _app.Fonts[kind] = file;

        /// <summary>What the person picks when the app asks the next time (#186): a session to a file or folder. Without it they pick nothing.</summary>
        public void WillPick(Endpoint session, string name)
        {
            _app.PickedSession = session;
            _app.PickedName = name;
        }

        /// <summary>What the app asked for last, and the name that it proposed.</summary>
        public (PickKind Kind, string Name)? AskedFor => _app.AskedFor;

        /// <summary>Makes an authority one that the system trusts (#93), for <see cref="NetworkAccess.ConnectSecurely(string, ushort, ulong, out TlsStream, out TlsFailure, string[])"/>. There are none at first.</summary>
        /// <param name="certificate">Its certificate; false when it cannot be one.</param>
        public bool TrustAuthority(byte[] certificate)
        {
            if (Certificate.Read(certificate) is not { CanBeRoot: true } root)
                return false;
            _app.Roots.Add(root);
            return true;
        }

        /// <summary>Tells the app that the machine is about to stop (#79), if it asked with <see cref="NativeApi.Closing"/>. The system would end it 5 s later.</summary>
        public void StopMachine() => _app.Close();

        /// <summary>Ends this app's own capabilities: its later calls to Name and the Native API give PeerDied.</summary>
        public void Dispose()
        {
            HostIpc.Stop(_slots[NativeApi.ApiHandle]);
            HostIpc.Stop(_slots[NativeApi.NameHandle]);
        }

        private sealed class Services
        {
            public readonly Endpoint Name = HostIpc.Serve(new NameServiceDispatcher(new HostNameService()));
            public long Apps;
        }

        /// <summary>Name over its real registry. Rights are not checked: a host endpoint carries none.</summary>
        private sealed class HostNameService : INameService
        {
            private readonly object _lock = new();
            private readonly NameRegistry _registry = new();

            public Status Register(string name, Endpoint service)
            {
                if (!service.IsValid)
                    return Status.InvalidHandle;
                lock (_lock)
                    return _registry.Register(name, IpcServer.CallerBadge, service.Handle, out _);
            }

            public Status Lookup(string name, out Endpoint service)
            {
                lock (_lock)
                {
                    var status = _registry.Lookup(name, out var handle);
                    service = new Endpoint(status == Status.Ok ? handle : 0);
                    return status;
                }
            }

            public Status Unregister(string name)
            {
                lock (_lock)
                    return _registry.Unregister(name, IpcServer.CallerBadge, out _);
            }

            public Status NewIdentity(out Endpoint identity)
            {
                identity = default;
                return Status.MissingRights;        // an app is no delegator
            }
        }

        /// <summary>What an app may ask ApiNative. Init's calls are refused, as they are to an app in the system.</summary>
        private sealed class AppApi(string name) : INativeApi
        {
            private Notification _closing;

            public Endpoint Session { get; set; }

            public AppAccess Reaches { get; set; }

            public Endpoint OwnFiles { get; set; }

            public Endpoint SharedFiles { get; set; }

            public FileRights SharedRights { get; set; }

            public Endpoint Screen { get; set; }

            public Dictionary<FontKind, byte[]> Fonts { get; } = [];

            public Status WhoAmI(out string me)
            {
                me = name;
                return Status.Ok;
            }

            public Status StartApp(string program, string arguments, Notification ended, out ulong app)
            {
                app = 0;
                return Status.MissingRights;
            }

            public Status StartCommand(string program, string text, Notification ended, Endpoint files, out ulong app)
            {
                app = 0;
                return Status.MissingRights;
            }

            public Status StartForDebugging(string name, string arguments, out ulong process)
            {
                process = 0;
                return Status.MissingRights;
            }

            public Status Handed(out Endpoint files, out string text)
            {
                files = default;
                text = string.Empty;
                return Status.NotFound;
            }

            public Status AppExitStatus(ulong app, out ulong code)
            {
                code = 0;
                return Status.MissingRights;
            }

            public Status UseTerminal(uint number, Endpoint console) => Status.MissingRights;

            public Status UseServices(Endpoint time, Endpoint console) => Status.MissingRights;

            public Status UseLogAndConfig(Endpoint log, Endpoint config) => Status.MissingRights;

            public Status UseFiles(Endpoint files, Endpoint shared) => Status.MissingRights;

            public Status UsePackages(Endpoint packages) => Status.MissingRights;

            public Status UseNetwork(Endpoint network) => Status.MissingRights;

            public Status UseDisplay(Endpoint display) => Status.MissingRights;

            private Notification _returned;

            public int WindowSessions { get; private set; }

            public void TellReturned() => _returned.Signal(INativeApi.ReturnedBit);

            public Status ServiceReturned() => Status.MissingRights;

            public Status Gui(Notification returned, out Endpoint session)
            {
                WindowSessions++;
                _returned = returned.ForSignalling(out _);
                session = Screen;
                return session.IsValid ? Status.Ok : Status.NotFound;
            }

            public Status UseFont(FontKind kind, MemoryObject font, uint length) => Status.MissingRights;

            public Endpoint PickedSession { get; set; }

            public string PickedName { get; set; } = string.Empty;

            public (PickKind Kind, string Name)? AskedFor { get; private set; }

            public Status UsePicker(Endpoint picker) => Status.MissingRights;

            public Status PickFile(PickKind kind, string name, Notification done)
            {
                if (!Screen.IsValid)
                    return Status.NotFound;
                AskedFor = (kind, name);
                done.Signal(IPicker.DoneBit);
                return Status.Ok;
            }

            public Status Picked(out Endpoint session, out string name)
            {
                session = PickedSession;
                name = session.IsValid ? PickedName : string.Empty;
                PickedSession = default;
                PickedName = string.Empty;
                return session.IsValid ? Status.Ok : Status.NotFound;
            }

            public Status Font(FontKind kind, out MemoryObject font, out uint length)
            {
                font = default;
                length = 0;
                if (!Fonts.TryGetValue(kind, out var file))
                    return Status.NotFound;
                var memory = PageBuffer.Allocate((file.Length + PageBuffer.PageBytes - 1) / PageBuffer.PageBytes, out var status);
                if (memory == null)
                    return status;
                memory.Write(0, file);
                font = memory.Detach();
                length = (uint)file.Length;
                return Status.Ok;
            }

            public Status AllowListening() => Session.IsValid ? Status.Ok : Status.MissingRights;

            public Status RunningApp(uint index, out string running)
            {
                running = string.Empty;
                return Status.MissingRights;
            }

            public Status UsePermissions(Endpoint permissions) => Status.MissingRights;

            public Status Service(AppPermissions service, out Endpoint endpoint)
            {
                endpoint = default;
                return Status.NotFound;
            }

            public Status DeclaredBy(string app, out AppPermissions declared, out string listening)
            {
                declared = AppPermissions.None;
                listening = string.Empty;
                return Status.MissingRights;
            }

            public List<Certificate> Roots { get; } = [];

            public Status TrustedRoot(ReadOnlySpan<byte> subjectHash, uint index, out byte[] key, out ulong notAfter, out ulong lastIssue)
            {
                key = [];
                notAfter = lastIssue = 0;
                foreach (var each in Roots)
                {
                    if (!subjectHash.SequenceEqual(Sha256.Hash(each.Subject)) || index-- != 0)
                        continue;
                    key = each.KeyInfo;
                    notAfter = (ulong)each.NotAfter;
                    lastIssue = long.MaxValue;
                    return Status.Ok;
                }

                return Status.NotFound;
            }

            public Status Network(AppAccess wanted, out Endpoint session, out AppAccess allowed)
            {
                session = Session;
                allowed = Reaches;
                return session.IsValid ? Status.Ok : Status.NotFound;
            }

            public Status WatchClosing(Notification closing)
            {
                // The caller closes what it sent, as it does in the system, where the receiver has a copy.
                _closing = closing.ForSignalling(out var status);
                return status;
            }

            public void Close() => _closing.Signal(INativeApi.ClosingBit);

            public Status CloseApps() => Status.MissingRights;

            public Status Data(out Endpoint session)
            {
                session = OwnFiles;
                return session.IsValid ? Status.Ok : Status.NotFound;
            }

            public Status SharedData(FileRights wanted, out Endpoint session, out FileRights allowed)
            {
                session = SharedFiles;
                allowed = wanted & SharedRights;
                return !session.IsValid ? Status.NotFound : allowed == FileRights.None ? Status.MissingRights : Status.Ok;
            }

            public Status Log(out Endpoint writer)
            {
                writer = default;
                return Status.NotFound;
            }

            public Status Config(out Endpoint section)
            {
                section = default;
                return Status.NotFound;
            }
        }
    }
}

namespace DotOS.User.Runtime
{
    /// <summary>
    /// The app's initial handles on the host (#126), which <see cref="DotOS.Sdk.Testing.HostApi"/> fills in. They follow
    /// the test's execution context, so tests running at once each have their own.
    /// </summary>
    public static class InitialHandles
    {
        public const int FirstGrant = 3;
        internal const int SlotCount = 12;

        private static readonly AsyncLocal<Endpoint[]> s_slots = new();

        public static ulong Get(int index)
        {
            var slots = s_slots.Value;
            return slots == null || index < 0 || index >= slots.Length ? 0 : slots[index].Handle;
        }

        internal static void Use(Endpoint[] slots) => s_slots.Value = slots;
    }
}
