using System;
using System.Threading;
using System.Threading.Tasks;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Tls;
using DotOS.User.Runtime;

namespace DotOS.Api
{
    /// <summary>
    /// The network (#90), from <see cref="NativeApi.Network"/>, as far as the manifest's <c>network</c> goes and the owner allowed (<see cref="Reaches"/>): elsewhere calls
    /// give <see cref="Status.MissingRights"/>. Names need <c>internet</c>, besides <c>localhost</c>. An app may have 16 connections, 8 sockets of UDP, 4 searches for a name and 4 pings at once;
    /// beyond that it gets <see cref="Status.QuotaExceeded"/>.
    /// </summary>
    public sealed class NetworkAccess
    {
        private const ulong NanosecondsPerSecond = 1_000_000_000;
        private const ulong NanosecondsPerMillisecond = 1_000_000;
        private const ulong PingGraceNanoseconds = 5 * NanosecondsPerSecond;

        private readonly Endpoint _session;
        private readonly AppNetworkProxy _network;

        internal NetworkAccess(Endpoint session, AppAccess reaches)
        {
            _session = session;
            Reaches = reaches;
            _network = new AppNetworkProxy(session);
        }

        /// <summary>With whom the app may talk (#223). When the owner takes something of it away, everything here gives <see cref="Status.PeerDied"/>, and a new one says what is left.</summary>
        public AppAccess Reaches { get; }

        /// <summary>
        /// The addresses of a name, the best to try first; <see cref="Status.NotFound"/> when it has none, <see cref="Status.TimedOut"/> when no server for names
        /// answers, <see cref="Status.WouldBlock"/> when the network has not named one, as before it is up. Only encryption with a certificate shows that
        /// the machine there is the one that was meant.
        /// </summary>
        public Status Find(string name, ulong timeoutNanoseconds, out NetworkAddress[] addresses)
        {
            addresses = Array.Empty<NetworkAddress>();
            if (NetworkAddress.TryParse(name, out var address))
            {
                addresses = new[] { address };
                return Status.Ok;
            }

            var status = SocketSignal.Create(out var signal);
            if (status != Status.Ok)
                return status;
            var wait = new SocketWait(new SocketEvents(signal, false), timeoutNanoseconds);
            var done = signal.ForSocket(out status);
            if (status == Status.Ok)
            {
                status = _network.BeginLookup(name, AddressKinds.Both, done, out var lookup);
                done.Close();
                if (status == Status.Ok)
                {
                    LookupResult result;
                    byte[] bytes;
                    while ((status = _network.EndLookup(lookup, out result, out bytes)) == Status.WouldBlock && (status = wait.Next()) == Status.Ok)
                    {
                    }

                    if (status == Status.Ok)
                        status = Read(result, bytes, out addresses);
                }
            }

            signal.Close();
            return status;
        }

        /// <summary>The same, to await (#251). A search that is cancelled counts among the 4 until it has ended, half a minute at most.</summary>
        public async Task<(Status Status, NetworkAddress[] Addresses)> FindAsync(string name, ulong timeoutNanoseconds = 0, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            var addresses = Array.Empty<NetworkAddress>();
            if (NetworkAddress.TryParse(name, out var address))
                return (Status.Ok, new[] { address });
            var source = SignalHub.Add(isAlone: false, out var status);
            if (source == null)
                return (status, addresses);
            try
            {
                var wait = new SocketWait(new SocketEvents(source), timeoutNanoseconds);
                var done = source.ForSignalling(out status);
                if (status != Status.Ok)
                    return (status, addresses);
                status = _network.BeginLookup(name, AddressKinds.Both, done, out var lookup);
                done.Close();
                var result = default(LookupResult);
                var bytes = Array.Empty<byte>();
                while (status == Status.Ok && (status = _network.EndLookup(lookup, out result, out bytes)) == Status.WouldBlock)
                    status = await wait.NextAsync(token).ConfigureAwait(false);
                if (status == Status.Ok)
                    status = Read(result, bytes, out addresses);
                return (status, addresses);
            }
            finally
            {
                source.Close();
            }
        }

        /// <summary>Opens a connection to a machine by its name or address, trying each address that it has.</summary>
        /// <param name="timeoutNanoseconds">For all of it; 0 for as long as it takes.</param>
        public Status Connect(string host, ushort port, ulong timeoutNanoseconds, out TcpSocket socket)
        {
            socket = null;
            var limit = new TimeLimit(timeoutNanoseconds);
            var status = Find(host, timeoutNanoseconds, out var addresses);
            for (var i = 0; status == Status.Ok && i < addresses.Length; i++)
            {
                // The first may be silent, and the others are to have their turn.
                if (!limit.TryGetShare(addresses.Length - i, out var left))
                    return Status.TimedOut;
                var opened = Connect(addresses[i], port, left, out socket);
                if (opened == Status.Ok || i == addresses.Length - 1)
                    return opened;
            }

            return status;
        }

        /// <summary>The same, to await (#251). When it is cancelled the connection is closed.</summary>
        public async Task<(Status Status, TcpSocket Socket)> ConnectAsync(string host, ushort port, ulong timeoutNanoseconds = 0, CancellationToken token = default)
        {
            var limit = new TimeLimit(timeoutNanoseconds);
            var (status, addresses) = await FindAsync(host, timeoutNanoseconds, token).ConfigureAwait(false);
            for (var i = 0; status == Status.Ok && i < addresses.Length; i++)
            {
                if (!limit.TryGetShare(addresses.Length - i, out var left))
                    return (Status.TimedOut, null);
                var opened = await ConnectAsync(addresses[i], port, left, token).ConfigureAwait(false);
                if (opened.Status == Status.Ok || i == addresses.Length - 1)
                    return opened;
            }

            return (status, null);
        }

        /// <summary>The same for an address.</summary>
        public async Task<(Status Status, TcpSocket Socket)> ConnectAsync(NetworkAddress address, ushort port, ulong timeoutNanoseconds = 0, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            var source = SignalHub.Add(isAlone: false, out var status);
            if (source == null)
                return (status, null);
            var changed = source.ForSignalling(out status);
            TcpSocket socket = null;
            if (status == Status.Ok)
                status = BeginConnect(address, port, changed, new SocketEvents(source), out socket);
            if (status != Status.Ok)
            {
                source.Close();
                return (status, null);
            }

            var isOpen = false;
            try
            {
                status = await socket.WaitUntilOpenAsync(timeoutNanoseconds, token).ConfigureAwait(false);
                isOpen = status == Status.Ok;
                return (status, isOpen ? socket : null);
            }
            finally
            {
                if (!isOpen)
                    socket.Close();
            }
        }

        /// <summary>Opens a connection, and waits until it is open.</summary>
        /// <param name="timeoutNanoseconds">0 for as long as it takes.</param>
        public Status Connect(NetworkAddress address, ushort port, ulong timeoutNanoseconds, out TcpSocket socket)
        {
            var status = SocketSignal.Create(out var signal);
            socket = null;
            if (status != Status.Ok)
                return status;
            status = BeginConnect(address, port, signal, false, out socket);
            if (status != Status.Ok)
            {
                signal.Close();
                return status;
            }

            status = socket.WaitUntilOpen(timeoutNanoseconds);
            if (status == Status.Ok)
                return status;
            socket.Close();
            socket = null;
            return status;
        }

        /// <summary>
        /// Opens a connection with TLS (#93) to a server that shows by its certificate that it is <paramref name="host"/>, a name or an address. The app's manifest needs
        /// <c>time</c> among its services, as certificates run out: <see cref="Status.NotFound"/> without it. The statuses are those of <see cref="Connect(string, ushort, ulong, out TcpSocket)"/> and
        /// <see cref="TlsStream.Open"/>.
        /// </summary>
        /// <param name="timeoutNanoseconds">For all of it; 0 for as long as it takes.</param>
        /// <param name="protocols">What can be spoken inside, best first, such as "http/1.1".</param>
        public Status ConnectSecurely(string host, ushort port, ulong timeoutNanoseconds, out TlsStream stream, out TlsFailure failure, params string[] protocols)
        {
            var roots = NativeApi.Roots();
            var status = ConnectSecurely(host, port, roots, timeoutNanoseconds, out stream, out failure, protocols);
            // That nobody could be asked is not the server's fault.
            if (failure.Certificate != CertificateProblem.NotTrusted || roots.Status == Status.Ok)
                return status;
            failure = default;
            return roots.Status;
        }

        /// <param name="roots">Whose word counts, instead of the system's authorities: for an app that has its own server.</param>
        public Status ConnectSecurely(string host, ushort port, ITrustedRoots roots, ulong timeoutNanoseconds, out TlsStream stream, out TlsFailure failure, params string[] protocols)
        {
            stream = null;
            failure = default;
            var status = BeginSecurely(host, out var name, out var time);
            if (status != Status.Ok)
                return status;
            var limit = new TimeLimit(timeoutNanoseconds);
            status = Connect(host, port, timeoutNanoseconds, out var socket);
            if (status != Status.Ok)
                return status;
            if (!limit.TryGet(out var left))
            {
                socket.Close();
                return Status.TimedOut;
            }

            return TlsStream.Open(socket, name, roots, SecondsNow(time), left, out stream, out failure, protocols);
        }

        /// <summary>
        /// The same as <see cref="ConnectSecurely(string, ushort, ulong, out TlsStream, out TlsFailure, string[])"/>, to await (#253). When it is cancelled the connection is closed.
        /// </summary>
        public async Task<(Status Status, TlsStream Stream, TlsFailure Failure)> ConnectSecurelyAsync(string host, ushort port, ulong timeoutNanoseconds = 0,
            CancellationToken token = default, params string[] protocols)
        {
            var roots = NativeApi.Roots();
            var (status, stream, failure) = await ConnectSecurelyAsync(host, port, roots, timeoutNanoseconds, token, protocols).ConfigureAwait(false);
            // That nobody could be asked is not the server's fault.
            return failure.Certificate != CertificateProblem.NotTrusted || roots.Status == Status.Ok ? (status, stream, failure) : (roots.Status, null, default);
        }

        /// <param name="roots">Whose word counts, instead of the system's authorities.</param>
        public async Task<(Status Status, TlsStream Stream, TlsFailure Failure)> ConnectSecurelyAsync(string host, ushort port, ITrustedRoots roots, ulong timeoutNanoseconds = 0,
            CancellationToken token = default, params string[] protocols)
        {
            token.ThrowIfCancellationRequested();
            var status = BeginSecurely(host, out var name, out var time);
            if (status != Status.Ok)
                return (status, null, default);
            var limit = new TimeLimit(timeoutNanoseconds);
            var (connected, socket) = await ConnectAsync(host, port, timeoutNanoseconds, token).ConfigureAwait(false);
            if (connected != Status.Ok)
                return (connected, null, default);
            if (!limit.TryGet(out var left))
            {
                socket.Close();
                return (Status.TimedOut, null, default);
            }

            return await TlsStream.OpenAsync(socket, name, roots, SecondsNow(time), left, token, protocols).ConfigureAwait(false);
        }

        // Whom the certificate has to name, and what tells whether it is valid.
        private static Status BeginSecurely(string host, out ServerName name, out TimeProxy time)
        {
            time = null;
            name = NetworkAddress.TryParse(host, out var address) ? ServerName.FromAddress(address.ToBytes()) : ServerName.FromName(host);
            return name == null ? Status.InvalidArgument : NativeApi.Time(out time);
        }

        // Without a clock that was set no certificate is valid, and the failure says so.
        private static long SecondsNow(TimeProxy time) => time.UtcNow(out var nanoseconds) == Status.Ok ? (long)(nanoseconds / NanosecondsPerSecond) : 0;

        /// <summary>Begins to open a connection. <paramref name="signal"/> tells when <see cref="TcpSocket.GetState"/> gives something else, and later all that happens at it.</summary>
        public Status BeginConnect(NetworkAddress address, ushort port, SocketSignal signal, out TcpSocket socket) => BeginConnect(address, port, signal, true, out socket);

        public Status OpenUdp(out UdpSocket socket)
        {
            socket = null;
            var status = SocketSignal.Create(out var signal);
            if (status != Status.Ok)
                return status;
            status = OpenUdp(signal, false, out socket);
            if (status != Status.Ok)
                signal.Close();
            return status;
        }

        /// <param name="signal">Tells when a message has come.</param>
        public Status OpenUdp(SocketSignal signal, out UdpSocket socket) => OpenUdp(signal, true, out socket);

        /// <summary>
        /// Lets others connect at a port in the manifest's <c>listen</c> (#91). The owner is asked the first time, and this waits
        /// for the answer, two minutes at most. <see cref="Status.MissingRights"/> when it was not a yes, or for another port;
        /// <see cref="Status.AlreadyExists"/> when somebody has the port.
        /// </summary>
        public Status ListenTcp(ushort port, out TcpServer server)
        {
            server = null;
            var status = SocketSignal.Create(out var signal);
            if (status != Status.Ok)
                return status;
            status = ListenTcp(port, signal, false, out server);
            if (status != Status.Ok)
                signal.Close();
            return status;
        }

        /// <param name="signal">Tells when somebody has connected.</param>
        public Status ListenTcp(ushort port, SocketSignal signal, out TcpServer server) => ListenTcp(port, signal, true, out server);

        /// <summary>The same for UDP: a socket at a port in the manifest's <c>listen</c>, to which others can write first.</summary>
        public Status ListenUdp(ushort port, out UdpSocket socket)
        {
            socket = null;
            var status = SocketSignal.Create(out var signal);
            if (status != Status.Ok)
                return status;
            status = ListenUdp(port, signal, false, out socket);
            if (status != Status.Ok)
                signal.Close();
            return status;
        }

        /// <param name="signal">Tells when a message has come.</param>
        public Status ListenUdp(ushort port, SocketSignal signal, out UdpSocket socket) => ListenUdp(port, signal, true, out socket);

        /// <summary>
        /// Asks a machine whether it is there (#228), and waits for what comes of it. <see cref="Status.NotFound"/> when there is no way to it,
        /// <see cref="Status.MissingRights"/> when the app may not talk to it. Many machines do not answer although they are there.
        /// </summary>
        /// <param name="milliseconds">How long to wait, a minute at most.</param>
        /// <param name="nanoseconds">How long an answer took.</param>
        public Status Ping(NetworkAddress address, uint milliseconds, out PingResult result, out ulong nanoseconds)
        {
            result = PingResult.TimedOut;
            nanoseconds = 0;
            var status = SocketSignal.Create(out var signal);
            if (status != Status.Ok)
                return status;
            // Network says in time that nobody answered; if it does not, it is gone.
            var wait = new SocketWait(new SocketEvents(signal, false), milliseconds * NanosecondsPerMillisecond + PingGraceNanoseconds);
            var done = signal.ForSocket(out status);
            if (status == Status.Ok)
            {
                status = _network.BeginPing(address.High, address.Low, milliseconds, done, out var ping);
                done.Close();
                while (status == Status.Ok && (status = _network.EndPing(ping, out result, out nanoseconds)) == Status.WouldBlock)
                    status = wait.Next();
            }

            signal.Close();
            return status;
        }

        /// <summary>The sockets stay.</summary>
        public void Close() => _session.Close();

        private static Status Read(LookupResult result, byte[] bytes, out NetworkAddress[] addresses)
        {
            addresses = new NetworkAddress[bytes.Length / INetwork.AddressBytes];
            for (var i = 0; i < addresses.Length; i++)
            {
                ulong high = 0;
                ulong low = 0;
                for (var j = 0; j < INetwork.AddressBytes / 2; j++)
                {
                    high = (high << 8) | bytes[(i * INetwork.AddressBytes) + j];
                    low = (low << 8) | bytes[(i * INetwork.AddressBytes) + (INetwork.AddressBytes / 2) + j];
                }

                addresses[i] = new NetworkAddress(high, low);
            }

            return result switch
            {
                LookupResult.Found when addresses.Length != 0 => Status.Ok,
                LookupResult.NoAnswer => Status.TimedOut,
                LookupResult.NoServer => Status.WouldBlock,
                _ => Status.NotFound,
            };
        }

        private Status BeginConnect(NetworkAddress address, ushort port, SocketSignal signal, bool isShared, out TcpSocket socket)
        {
            socket = null;
            var changed = signal.ForSocket(out var status);
            return status == Status.Ok ? BeginConnect(address, port, changed, new SocketEvents(signal, isShared), out socket) : status;
        }

        private Status BeginConnect(NetworkAddress address, ushort port, Notification changed, SocketEvents events, out TcpSocket socket)
        {
            var status = _network.OpenTcp(address.High, address.Low, port, changed, out var endpoint);
            changed.Close();
            socket = status == Status.Ok ? new TcpSocket(endpoint, events) : null;
            return status;
        }

        private Status ListenTcp(ushort port, SocketSignal signal, bool isShared, out TcpServer server)
        {
            server = null;
            var arrived = default(Notification);
            var status = NativeApi.WaitForListening();
            if (status == Status.Ok)
                arrived = signal.ForSocket(out status);
            if (status != Status.Ok)
                return status;
            status = _network.ListenTcp(port, arrived, out var endpoint);
            arrived.Close();
            if (status == Status.Ok)
                server = new TcpServer(endpoint, new SocketEvents(signal, isShared));
            return status;
        }

        private Status ListenUdp(ushort port, SocketSignal signal, bool isShared, out UdpSocket socket)
        {
            socket = null;
            var arrived = default(Notification);
            var status = NativeApi.WaitForListening();
            if (status == Status.Ok)
                arrived = signal.ForSocket(out status);
            if (status != Status.Ok)
                return status;
            status = _network.ListenUdp(port, arrived, out var endpoint);
            arrived.Close();
            if (status == Status.Ok)
                socket = new UdpSocket(endpoint, new SocketEvents(signal, isShared));
            return status;
        }

        private Status OpenUdp(SocketSignal signal, bool isShared, out UdpSocket socket)
        {
            socket = null;
            var arrived = signal.ForSocket(out var status);
            if (status != Status.Ok)
                return status;
            status = _network.OpenUdp(arrived, out var endpoint);
            arrived.Close();
            if (status == Status.Ok)
                socket = new UdpSocket(endpoint, new SocketEvents(signal, isShared));
            return status;
        }
    }
}
