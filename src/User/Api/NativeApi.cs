using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Api
{
    /// <summary>
    /// The app's view of the Native API subsystem (#49). An app ApiNative started holds its own endpoint to ApiNative
    /// (<see cref="ApiHandle"/>) and its Name identity (<see cref="NameHandle"/>), then (#59) a capability to each service its
    /// manifest declares and policy allows, in fixed slots: Time and Console; a slot it may not have is empty, and
    /// asking for it gives <see cref="Status.NotFound"/>.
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

        /// <summary>Time, when the manifest declares it; <see cref="Status.NotFound"/> otherwise.</summary>
        public static Status Time(out TimeProxy time) => Service(TimeHandle, handle => new TimeProxy(new Endpoint(handle)), out time);

        /// <summary>Console, when the manifest declares it; <see cref="Status.NotFound"/> otherwise.</summary>
        public static Status Console(out ConsoleProxy console) => Service(ConsoleHandle, handle => new ConsoleProxy(new Endpoint(handle)), out console);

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
        /// The app's own directory (#74), to read and write; paths in it start there and cannot leave it. <see cref="Status.NotFound"/> while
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
        /// The network (#90); <see cref="Status.NotFound"/> unless the manifest declares <c>network</c>, <see cref="Status.MissingRights"/> when the owner blocked the
        /// app (#91). After
        /// <see cref="Status.PeerDied"/> from <see cref="NetworkAccess"/> itself, ask again: the Network subsystem was restarted.
        /// </summary>
        public static Status Network(out NetworkAccess network)
        {
            Endpoint session = default;
            var status = FileCalls.UntilNotBusy(() => Api.Network(out session));
            network = status == Status.Ok ? new NetworkAccess(session) : null;
            return status;
        }

        /// <summary>
        /// The app's session at the screen (#95), for <see cref="Window"/>; <see cref="Status.NotFound"/> unless the manifest's <c>services</c> have <c>windows</c>, and on a
        /// machine without a screen.
        /// </summary>
        internal static Status Windows(out AppDisplayProxy display)
        {
            Endpoint session = default;
            var status = FileCalls.UntilNotBusy(() => Api.Windows(out session));
            display = status == Status.Ok ? new AppDisplayProxy(session) : null;
            return status;
        }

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

        private static Status Service<T>(int slot, System.Func<ulong, T> make, out T proxy)
            where T : class
        {
            var handle = InitialHandles.Get(slot);
            proxy = handle == 0 ? null : make(handle);
            return handle == 0 ? Status.NotFound : Status.Ok;
        }
    }
}
