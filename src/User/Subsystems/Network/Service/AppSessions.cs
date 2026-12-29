#nullable enable
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// The network for apps (#90), on an endpoint of its own: the badge of each caller is the app that ApiNative named. An app's session is there for as
    /// long as ApiNative keeps the notification that it gave with it.
    /// </summary>
    internal sealed class AppSessions : IAppNetwork
    {
        /// <summary>Of all together there are enough for some apps that use up theirs.</summary>
        private const int MostApps = 64;

        private readonly StackRunner _runner;
        private readonly UdpSockets _udp;
        private readonly TcpSockets _tcp;
        private readonly Lookups _lookups;
        private readonly MintCapability _mint;
        private readonly Dictionary<ulong, Notification> _lives = new Dictionary<ulong, Notification>();

        public AppSessions(StackRunner runner, UdpSockets udp, TcpSockets tcp, Lookups lookups, MintCapability mint)
        {
            _runner = runner;
            _udp = udp;
            _tcp = tcp;
            _lookups = lookups;
            _mint = mint;
        }

        /// <summary>A capability to the session of an app, which is made when it has none. <paramref name="life"/> is this one's from now on.</summary>
        public Status Open(ulong app, Notification life, out Endpoint session)
        {
            session = default;
            _runner.Enter();
            var isKnown = _lives.TryGetValue(app, out var known);
            var status = app == 0 ? Status.InvalidArgument : isKnown || _lives.Count < MostApps ? Status.Ok : Status.QuotaExceeded;
            if (status == Status.Ok)
                session = _mint(app, out status);
            if (status == Status.Ok)
            {
                // The latest counts: the app may have ended and been started again.
                if (isKnown)
                    known.Close();
                _lives[app] = life;
            }

            _runner.Leave();
            if (status != Status.Ok)
                life.Close();
            return status;
        }

        /// <summary>Forgets the apps that have ended; with the lock held.</summary>
        public void Sweep()
        {
            var gone = new List<ulong>();
            foreach (var each in _lives)
            {
                if (each.Value.Signal(0) != Status.Ok)
                    gone.Add(each.Key);
            }

            foreach (var app in gone)
            {
                _lives[app].Close();
                _lives.Remove(app);
            }
        }

        public Status OpenTcp(ulong high, ulong low, ushort port, Notification changed, out Endpoint socket)
        {
            socket = default;
            if (!TryGetApp(out var app))
            {
                changed.Close();
                return Status.PeerDied;
            }

            var status = _tcp.Open(new IpAddress(high, low), port, changed, app, out socket);
            if (status == Status.Ok)
                IpcServer.ReleaseAfterReply(socket.Handle);
            return status;
        }

        public Status OpenUdp(Notification arrived, out Endpoint socket)
        {
            socket = default;
            if (!TryGetApp(out var app))
            {
                arrived.Close();
                return Status.PeerDied;
            }

            ushort port = 0;
            var status = _udp.Open(IpAddress.Any6, ref port, arrived, app, out socket);
            if (status == Status.Ok)
                IpcServer.ReleaseAfterReply(socket.Handle);
            return status;
        }

        public Status BeginLookup(string name, AddressKinds kinds, Notification done, out ulong lookup)
        {
            lookup = 0;
            if (TryGetApp(out _))
                return _lookups.Begin(name, kinds, done, Lookups.MostOfOneApp, out lookup);
            done.Close();
            return Status.PeerDied;
        }

        public Status EndLookup(ulong lookup, out LookupResult result, out byte[] addresses) => _lookups.End(lookup, out result, out addresses);

        private bool TryGetApp(out ulong app)
        {
            app = IpcServer.CallerBadge;
            _runner.Enter();
            var isThere = _lives.ContainsKey(app);
            _runner.Leave();
            return isThere;
        }
    }
}
