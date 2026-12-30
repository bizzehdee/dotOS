#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.NetworkSubsystem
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
        private readonly Pings _pings;
        private readonly MintCapability _mint;
        private readonly TcpListeners _listeners;
        private readonly Dictionary<ulong, Entry> _apps = new Dictionary<ulong, Entry>();

        public AppSessions(StackRunner runner, UdpSockets udp, TcpSockets tcp, TcpListeners listeners, Lookups lookups, Pings pings, MintCapability mint)
        {
            _runner = runner;
            _udp = udp;
            _tcp = tcp;
            _listeners = listeners;
            _lookups = lookups;
            _pings = pings;
            _mint = mint;
        }

        /// <summary>A capability to the session of an app, which is made when it has none. <paramref name="life"/> is this one's from now on.</summary>
        public Status Open(ulong app, AppAccess access, ReadOnlySpan<byte> ports, Notification life, out Endpoint session)
        {
            session = default;
            _runner.Enter();
            var isKnown = _apps.TryGetValue(app, out var entry);
            var status = app == 0 || ports.Length > ListenPorts.Most * ListenPorts.EntryBytes ? Status.InvalidArgument
                : isKnown || _apps.Count < MostApps ? Status.Ok : Status.QuotaExceeded;
            if (status == Status.Ok)
                session = _mint(app, out status);
            if (status == Status.Ok)
            {
                // The latest counts: the app may have ended and been started again.
                if (isKnown)
                    entry!.Life.Close();
                else
                    _apps[app] = entry = new Entry(new NetworkApp(_runner.Stack));
                entry!.Life = life;
                if ((entry.App.Access & ~access) != 0 || !ports.SequenceEqual(entry.App.Ports))
                    CloseAllOf(entry.App);
                entry.App.Access = access;
                entry.App.Ports = ports.ToArray();
            }

            _runner.Leave();
            if (status != Status.Ok)
                life.Close();
            return status;
        }

        public void End(ulong app)
        {
            _runner.Enter();
            if (_apps.TryGetValue(app, out var entry))
            {
                entry.App.Access = AppAccess.None;
                CloseAllOf(entry.App);
                entry.Life.Close();
                _apps.Remove(app);
            }

            _runner.Leave();
        }

        /// <summary>Forgets the apps that have ended; with the lock held.</summary>
        public void Sweep()
        {
            var gone = new List<ulong>();
            foreach (var each in _apps)
            {
                if (each.Value.Life.Signal(0) != Status.Ok)
                    gone.Add(each.Key);
            }

            foreach (var app in gone)
            {
                _apps[app].Life.Close();
                _apps.Remove(app);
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

            var status = _tcp.Open(new IpAddress(high, low), port, changed, app!, out socket);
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
            var status = _udp.Open(IpAddress.Any6, ref port, arrived, app!, out socket);
            if (status == Status.Ok)
                IpcServer.ReleaseAfterReply(socket.Handle);
            return status;
        }

        public Status BeginLookup(string name, AddressKinds kinds, Notification done, out ulong lookup)
        {
            lookup = 0;
            var isThere = TryGetApp(out var app);
            if (isThere && ((app!.Access & AppAccess.Internet) != 0 || (DnsName.TryNormalize(name ?? string.Empty, out var normal) && DnsName.IsLocal(normal))))
                return _lookups.Begin(name, kinds, done, Lookups.MostOfOneApp, out lookup);
            done.Close();
            return isThere ? Status.MissingRights : Status.PeerDied;
        }

        public Status EndLookup(ulong lookup, out LookupResult result, out byte[] addresses) => _lookups.End(lookup, out result, out addresses);

        public Status BeginPing(ulong high, ulong low, uint milliseconds, Notification done, out ulong ping)
        {
            if (TryGetApp(out var app))
                return _pings.Begin(high, low, milliseconds, done, app, out ping);
            ping = 0;
            done.Close();
            return Status.PeerDied;
        }

        public Status EndPing(ulong ping, out PingResult result, out ulong nanoseconds) => _pings.End(ping, out result, out nanoseconds);

        public Status ListenTcp(ushort port, Notification arrived, out Endpoint listener)
        {
            listener = default;
            var status = CanListen(port, out var app);
            if (status != Status.Ok)
            {
                arrived.Close();
                return status;
            }

            status = _listeners.Open(IpAddress.Any6, ref port, arrived, app, out listener);
            if (status == Status.Ok)
                IpcServer.ReleaseAfterReply(listener.Handle);
            return status;
        }

        public Status ListenUdp(ushort port, Notification arrived, out Endpoint socket)
        {
            socket = default;
            var status = CanListen(port, out var app);
            if (status != Status.Ok)
            {
                arrived.Close();
                return status;
            }

            status = _udp.Open(IpAddress.Any6, ref port, arrived, app, out socket);
            if (status == Status.Ok)
                IpcServer.ReleaseAfterReply(socket.Handle);
            return status;
        }

        // Port 0 would be a random one. Whether the app may have the port they look at who open it.
        private Status CanListen(ushort port, out NetworkApp? app) => !TryGetApp(out app) ? Status.PeerDied : port == 0 ? Status.InvalidArgument : Status.Ok;

        private void CloseAllOf(NetworkApp app)
        {
            _udp.CloseAllOf(app);
            _listeners.CloseAllOf(app);
            _tcp.CloseAllOf(app);
        }

        private bool TryGetApp(out NetworkApp? app)
        {
            _runner.Enter();
            app = _apps.TryGetValue(IpcServer.CallerBadge, out var entry) ? entry.App : null;
            _runner.Leave();
            return app != null;
        }

        private sealed class Entry
        {
            public Entry(NetworkApp app) => App = app;

            public NetworkApp App { get; }

            public Notification Life { get; set; }
        }
    }
}
