using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Api
{
    /// <summary>
    /// The app's view of the Native API subsystem (#49). An app ApiNative started holds its own endpoint to ApiNative
    /// (<see cref="ApiHandle"/>) and its Name identity (<see cref="NameHandle"/>), then (#59) a capability to each service its
    /// manifest declares and policy allows, in fixed slots: Time, Console and Input; a slot it may not have is empty, and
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

        /// <summary>The initial handle of the app's subscriber capability to Input (#59), 0 unless its manifest declares <c>input</c>.</summary>
        public const int InputHandle = InitialHandles.FirstGrant + 4;

        /// <summary>Time, when the manifest declares it; <see cref="Status.NotFound"/> otherwise.</summary>
        public static Status Time(out TimeProxy time) => Service(TimeHandle, handle => new TimeProxy(new Endpoint(handle)), out time);

        /// <summary>Console, when the manifest declares it; <see cref="Status.NotFound"/> otherwise.</summary>
        public static Status Console(out ConsoleProxy console) => Service(ConsoleHandle, handle => new ConsoleProxy(new Endpoint(handle)), out console);

        /// <summary>Input, as a subscriber, when the manifest declares it; <see cref="Status.NotFound"/> otherwise.</summary>
        public static Status Input(out InputProxy input) => Service(InputHandle, handle => new InputProxy(new Endpoint(handle)), out input);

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
