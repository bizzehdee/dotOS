#nullable enable
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.ApiNative
{
    /// <summary>One run of an app, as far as the network goes.</summary>
    internal sealed class NetworkRun
    {
        public NetworkRun(ulong app, string name)
        {
            App = app;
            Name = name;
        }

        public ulong App { get; }

        public string Name { get; }

        /// <summary>Its session at Network is there for as long as this. This and all that follows under the lock of <see cref="AppNetworks"/>.</summary>
        public Notification Life { get; set; }

        /// <summary>What that session allows.</summary>
        public AppAccess Given { get; set; }

        /// <summary>How often it ended.</summary>
        public int Ends { get; set; }

        public bool IsOpening { get; set; }
    }

    /// <summary>What apps get of the network (#90, #91): what their manifests say, less what the owner took away (<see cref="AppGrants"/>).</summary>
    internal sealed class AppNetworks
    {
        private readonly AppGrants _grants;
        private readonly Lock _lock = new Lock();
        private INetwork? _network;

        public AppNetworks(AppGrants grants) => _grants = grants;

        /// <summary>Once. False when it was done already.</summary>
        public bool Use(INetwork network)
        {
            _lock.Enter();
            var isFirst = _network == null;
            _network ??= network;
            _lock.Exit();
            return isFirst;
        }

        /// <summary>
        /// A session for the app. <see cref="Status.NotFound"/> when its manifest does not have the network, <see cref="Status.MissingRights"/> when the owner took it away,
        /// <see cref="Status.WouldBlock"/> when that was changed just now.
        /// </summary>
        public Status Open(NetworkRun run, AppManifest manifest, out Endpoint session)
        {
            session = default;
            if (manifest.Network == AppAccess.None || _network == null)
                return Status.NotFound;
            _lock.Enter();
            var isBusy = run.IsOpening;
            run.IsOpening = true;
            var ends = run.Ends;
            var life = run.Life;
            _lock.Exit();
            // One call for each app at a time: Network may be starting again.
            if (isBusy)
                return Status.WouldBlock;

            var status = Status.Ok;
            if (!life.IsValid)
                life = Notification.Create(out status);
            if (status == Status.Ok)
                status = Give(run, manifest, life, out session);

            _lock.Enter();
            // It may have ended meanwhile, and nobody closed this for it.
            var isOver = run.Ends != ends;
            if (!isOver)
                run.Life = life;
            run.IsOpening = false;
            _lock.Exit();
            if (isOver && life.IsValid)
                life.Close();
            // What the owner took away while this was made did not find it.
            if (status == Status.Ok && Check(run, manifest))
            {
                session.Close();
                session = default;
                return Status.WouldBlock;
            }

            return status;
        }

        /// <summary>
        /// Whether the app may let others begin. <see cref="Status.WouldBlock"/> while the owner is asked. With <see cref="Status.Ok"/> its session
        /// allows it.
        /// </summary>
        public Status AllowListening(NetworkRun run, AppManifest manifest)
        {
            if (manifest.Ports.Length == 0 || (_grants.Allowed(run.Name, manifest) & AppPermissions.Network) == 0)
                return Status.MissingRights;
            var status = NetworkQuestion.IsNeeded(manifest) ? _grants.Listening(run.Name, run.App, manifest, mayAsk: true) : Status.Ok;
            return status == Status.Ok ? Renew(run, manifest) : status;
        }

        /// <summary>The app ended; it may start again.</summary>
        public void End(NetworkRun run)
        {
            _lock.Enter();
            run.Ends++;
            run.Given = AppAccess.None;
            var life = run.Life;
            run.Life = default;
            _lock.Exit();
            if (life.IsValid)
                life.Close();
        }

        /// <summary>Takes its session from an app when that allows more than the owner does by now, its sockets with it. What it may still have it gets when it asks again.</summary>
        public bool Check(NetworkRun run, AppManifest manifest)
        {
            _lock.Enter();
            var given = run.Given;
            _lock.Exit();
            if (given == AppAccess.None || !TryAccess(run, manifest, out var access) || (given & ~access) == 0)
                return false;
            _lock.Enter();
            run.Given = AppAccess.None;
            _lock.Exit();
            _network?.EndApp(run.App);
            return true;
        }

        // What it may do now; false when Permissions did not answer.
        private bool TryAccess(NetworkRun run, AppManifest manifest, out AppAccess access)
        {
            var isKnown = _grants.TryAllowed(run.Name, manifest, out var allowed);
            access = (AppAccess)((uint)(allowed & AppPermissions.Network) >> PermissionList.NetworkShift);
            if (access == AppAccess.None || manifest.Ports.Length == 0)
                return isKnown;
            var status = NetworkQuestion.IsNeeded(manifest) ? _grants.Listening(run.Name, run.App, manifest, mayAsk: false) : Status.Ok;
            if (status == Status.Ok)
                access |= AppAccess.Listen;
            return isKnown && status is (Status.Ok or Status.NotFound or Status.MissingRights);
        }

        // The session that the app has may be from before it was allowed to listen.
        private Status Renew(NetworkRun run, AppManifest manifest)
        {
            _lock.Enter();
            var life = run.Life;
            _lock.Exit();
            if (!life.IsValid)
                return Status.PeerDied;
            var status = Give(run, manifest, life, out var session);
            if (status == Status.Ok)
                session.Close();                            // a second capability to the same
            return status;
        }

        private Status Give(NetworkRun run, AppManifest manifest, Notification life, out Endpoint session)
        {
            session = default;
            TryAccess(run, manifest, out var access);
            if (access == AppAccess.None)
                return Status.MissingRights;
            var signaller = life.ForSignalling(out var status);
            if (status != Status.Ok)
                return status;
            // Before it is given, so that nothing is taken away unseen in between.
            _lock.Enter();
            run.Given = access;
            _lock.Exit();
            status = _network!.OpenForApp(run.App, access, manifest.Ports, signaller, out session);
            signaller.Close();
            return status;
        }
    }
}
