using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Api
{
    /// <summary>
    /// The app's view of the Native API subsystem (#49). An app ApiNative started holds its own endpoint to ApiNative
    /// (<see cref="ApiHandle"/>) and its Name identity (<see cref="NameHandle"/>), then (#59) a capability to each service its
    /// manifest declares and policy allows, in fixed slots: Time and Console; a slot it may not have is empty.
    /// </summary>
    public static class NativeApi
    {
        /// <summary>The initial handle of the app's endpoint to ApiNative.</summary>
        public const int ApiHandle = InitialHandles.FirstGrant;

        /// <summary>The initial handle of the app's Name identity.</summary>
        public const int NameHandle = InitialHandles.FirstGrant + 1;

        /// <summary>Whether this process was started by ApiNative, so <see cref="WhoAmI"/> and <see cref="Names"/> work.</summary>
        public static bool IsAvailable => InitialHandles.Get(ApiHandle) != 0 && InitialHandles.Get(NameHandle) != 0;

        /// <summary>The initial handle of the app's capability to Time (#59), 0 unless its manifest declares <c>time</c>.</summary>
        public const int TimeHandle = InitialHandles.FirstGrant + 2;

        /// <summary>The initial handle of the app's capability to Console (#59), 0 unless its manifest declares <c>console</c>.</summary>
        public const int ConsoleHandle = InitialHandles.FirstGrant + 3;

        /// <summary>
        /// Time, when the manifest declares it; <see cref="Status.NotFound"/> otherwise, and <see cref="Status.MissingRights"/> when the owner took it away (#213). That can happen
        /// at any time: calls through what the app has give <see cref="Status.InvalidHandle"/> from then on, and asking here again says why.
        /// </summary>
        public static Status Time(out TimeProxy time) => Service(TimeHandle, AppPermissions.Time, handle => new TimeProxy(new Endpoint(handle)), out time);

        /// <summary>Console, as <see cref="Time"/>. After it was taken away its sessions are over, too.</summary>
        public static Status Console(out ConsoleProxy console) => Service(ConsoleHandle, AppPermissions.Console, handle => new ConsoleProxy(new Endpoint(handle)), out console);

        /// <summary>The app's own Log writer (#60), recorded as <c>app.&lt;name&gt;</c>.</summary>
        public static Status Log(out LogProxy log)
        {
            log = null;
            var status = Api.Log(out var writer);
            if (status == Status.Ok)
                log = new LogProxy(writer);
            return status;
        }

        /// <summary>The app's own Config section (#60), with the settings its manifest declares.</summary>
        public static Status Config(out ConfigProxy config)
        {
            config = null;
            var status = Api.Config(out var section);
            if (status == Status.Ok)
                config = new ConfigProxy(section);
            return status;
        }

        /// <summary>
        /// The app's own directory (#74): to read, and with <c>write</c> in the manifest's <c>data</c> to write, unless the owner took that away (#227); a change gives
        /// <see cref="Status.MissingRights"/> then. Paths in it start there and cannot leave it. <see cref="Status.NotFound"/> while
        /// there is no system volume. After <see cref="Status.PeerDied"/> or <see cref="Status.DeviceRemoved"/> from something in it, ask again.
        /// </summary>
        public static Status Data(out OpenedDirectory directory)
        {
            Endpoint session = default;
            var status = FileCalls.UntilNotBusy(() => Api.Data(out session));
            directory = status == Status.Ok ? new OpenedDirectory(session) : null;
            return status;
        }

        /// <summary>
        /// The directory that apps have in common (#227), with what the owner lets the app have of <paramref name="wanted"/>. They are asked the first time, which can take as long
        /// as they do. Any app that may change what is in there can change this one's files as well, so nothing private belongs there, and nothing in there is to be trusted.
        /// <see cref="Status.NotFound"/> unless the manifest's <c>data</c> has some of it, and while there is no system volume; <see cref="Status.MissingRights"/> when the app may have
        /// nothing of it. After <see cref="Status.PeerDied"/> from something in it, ask again: the owner may have changed their mind.
        /// </summary>
        /// <param name="allowed">What the app can do there, perhaps less than it wanted.</param>
        public static Status SharedData(FileRights wanted, out OpenedDirectory directory, out FileRights allowed)
        {
            Endpoint session = default;
            var given = FileRights.None;
            var status = FileCalls.UntilNotBusy(() => Api.SharedData(wanted, out session, out given));
            directory = status == Status.Ok ? new OpenedDirectory(session) : null;
            allowed = given;
            return status;
        }

        /// <summary>
        /// Gives <paramref name="closing"/>, which is signalled when the machine is about to stop (#79). The app has 5 s from then on to finish what
        /// it does and end; an app that never asked is ended at once.
        /// </summary>
        public static Status Closing(out Notification closing)
        {
            closing = Notification.Create(out var status);
            if (status != Status.Ok)
                return status;
            var signaller = closing.ForSignalling(out status);
            if (status == Status.Ok)
            {
                status = Api.WatchClosing(signaller);
                signaller.Close();
            }

            if (status != Status.Ok)
                closing.Close();
            return status;
        }

        /// <summary>
        /// The network (#90): as <see cref="Network(AppAccess, out NetworkAccess)"/>, with all that the manifest's <c>network</c> has.
        /// </summary>
        public static Status Network(out NetworkAccess network) => Network(AppAccess.Machine | AppAccess.Local | AppAccess.Internet, out network);

        /// <summary>
        /// The network, for an app that needs only some of it now (#223). The owner is asked about each part of <paramref name="wanted"/> that they have not decided about, one after
        /// the other, and this waits for the answers, two minutes at most for each. What the app has then is in <see cref="NetworkAccess.Reaches"/>, and it may be less than it asked for.
        /// <see cref="Status.NotFound"/> unless the manifest's <c>network</c> has some of it, <see cref="Status.MissingRights"/> when the app may have no network at all. After
        /// <see cref="Status.PeerDied"/> from <see cref="NetworkAccess"/> itself, ask again: the Network subsystem was restarted.
        /// </summary>
        public static Status Network(AppAccess wanted, out NetworkAccess network)
        {
            Endpoint session = default;
            var allowed = AppAccess.None;
            var status = FileCalls.UntilNotBusy(() => Api.Network(wanted, out session, out allowed));
            network = status == Status.Ok ? new NetworkAccess(session, allowed) : null;
            return status;
        }

        /// <summary>
        /// The app's session at the screen (#95), for <see cref="Window"/>; <see cref="Status.NotFound"/> unless the manifest's <c>services</c> have <c>gui</c>, and on a
        /// machine without a screen.
        /// </summary>
        internal static Status Gui(Notification returned, out Endpoint session) => Api.Gui(returned, out session);

        /// <summary>
        /// One of the system's fonts (#96), as a TrueType file; <see cref="Status.NotFound"/> on a machine without a screen, <see cref="Status.QuotaExceeded"/> when the app has
        /// not the memory for it, which takes twice the size of the file for a moment.
        /// </summary>
        public static Status Font(FontKind kind, out byte[] file)
        {
            file = null;
            MemoryObject memory = default;
            var length = 0u;
            var status = FileCalls.UntilNotBusy(() => Api.Font(kind, out memory, out length));
            if (status != Status.Ok)
                return status;
            // What an app cannot pay for does not arrive.
            var buffer = memory.IsValid ? PageBuffer.Open(memory, out status) : null;
            if (buffer == null)
            {
                memory.Close();
                return status == Status.Ok ? Status.QuotaExceeded : status;
            }

            if (length <= buffer.Length)
            {
                file = new byte[length];
                status = buffer.Read(0, file);
            }

            buffer.Close();
            return file == null ? Status.InvalidArgument : status;
        }

        /// <summary>
        /// Asks the person for a file or folder outside the app's own directory (#186), as <see cref="INativeApi.PickFile"/>, and returns at once.
        /// <c>GuiWindow.PickFile</c> does this and the rest.
        /// </summary>
        /// <param name="done">Stays the caller's. <see cref="IPicker.DoneBit"/> is signalled when there is an answer. Nobody signals when
        /// the system's dialog had to be started again; an app with windows hears of that, and uses <see cref="Window.PickFile"/>.</param>
        public static Status PickFile(PickKind kind, string name, Notification done)
        {
            var signaller = done.ForSignalling(out var status);
            if (status != Status.Ok)
                return status;
            status = Api.PickFile(kind, name, signaller);
            signaller.Close();
            return status;
        }

        /// <summary>
        /// The answer, once: a session to what was picked, for <see cref="OpenedFile.From"/> or <see cref="OpenedDirectory"/>, and its name. <see cref="Status.WouldBlock"/>
        /// while the person chooses; <see cref="Status.NotFound"/> when they picked nothing.
        /// </summary>
        public static Status Picked(out Endpoint session, out string name) => Api.Picked(out session, out name);

        /// <summary>
        /// Whether others may connect to the app (#91), without waiting: <see cref="Status.WouldBlock"/> while the owner is asked.
        /// <see cref="NetworkAccess.ListenTcp(ushort, out TcpServer)"/> does this itself, and waits.
        /// </summary>
        public static Status AllowListening() => Api.AllowListening();

        internal static Status WaitForListening()
        {
            // The owner may take two minutes.
            return FileCalls.UntilNotBusy(() => Api.AllowListening());
        }

        /// <summary>The authorities that the system trusts (#93), as the owner has them. An app can use a <c>RootList</c> of its own instead.</summary>
        internal static SystemRoots Roots() => new SystemRoots(Api);

        private static NativeApiProxy Api => new NativeApiProxy(new Endpoint(InitialHandles.Get(ApiHandle)));

        /// <summary>The program name ApiNative started this app as.</summary>
        public static Status WhoAmI(out string name) =>
            new NativeApiProxy(new Endpoint(InitialHandles.Get(ApiHandle))).WhoAmI(out name);

        // What was given after the start (#213), kept so that asking again does not make another.
        private static readonly ulong[] s_later = new ulong[2];

        // What the app got when it started, as long as it has that, and else a new one.
        private static Status Service<T>(int slot, AppPermissions service, System.Func<ulong, T> make, out T proxy)
            where T : class
        {
            var endpoint = new Endpoint(InitialHandles.Get(slot));
            var later = slot - TimeHandle;
            if (!endpoint.IsValid || endpoint.GetRights(out _) != Status.Ok)
                endpoint = new Endpoint(s_later[later]);
            var status = endpoint.IsValid ? endpoint.GetRights(out _) : Status.InvalidHandle;
            if (status != Status.Ok)
            {
                status = IsAvailable ? Api.Service(service, out endpoint) : Status.NotFound;
                s_later[later] = status == Status.Ok ? endpoint.Handle : 0;
            }

            proxy = status == Status.Ok ? make(endpoint.Handle) : null;
            return status;
        }
    }
}
