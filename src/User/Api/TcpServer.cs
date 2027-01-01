using System.Threading;
using System.Threading.Tasks;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.Api
{
    /// <summary>
    /// A port where others connect to the app (#91), from <see cref="NetworkAccess.ListenTcp(ushort, out TcpServer)"/>. Only those come in whom the manifest's
    /// <c>network</c> names. <see cref="Status.PeerDied"/> when the owner blocked the app or the Network subsystem was restarted.
    /// </summary>
    public sealed class TcpServer
    {
        private readonly Endpoint _endpoint;
        private readonly TcpListenerProxy _listener;
        private readonly SocketEvents _events;

        internal TcpServer(Endpoint endpoint, SocketEvents events)
        {
            _endpoint = endpoint;
            _listener = new TcpListenerProxy(endpoint);
            _events = events;
        }

        /// <summary>The next connection, without waiting; <see cref="Status.WouldBlock"/> when there is none.</summary>
        public Status TryAccept(out TcpSocket socket)
        {
            socket = null;
            var status = SocketSignal.Create(out var signal);
            if (status != Status.Ok)
                return status;
            status = TryAccept(signal, false, out socket);
            if (status != Status.Ok)
                signal.Close();
            return status;
        }

        /// <param name="signal">Tells what happens at the connection.</param>
        public Status TryAccept(SocketSignal signal, out TcpSocket socket) => TryAccept(signal, true, out socket);

        /// <summary>The next connection, once there is one.</summary>
        /// <param name="timeoutNanoseconds">0 for as long as it takes.</param>
        public Status Accept(ulong timeoutNanoseconds, out TcpSocket socket)
        {
            var wait = new SocketWait(_events, timeoutNanoseconds);
            Status status;
            while ((status = TryAccept(out socket)) == Status.WouldBlock && (status = wait.Next()) == Status.Ok)
            {
            }

            wait.End();
            return status;
        }

        /// <summary>
        /// The same, to await (#251). When it is cancelled nobody is lost: who connects is there for the next one. <see cref="Status.InvalidArgument"/> for a port with a
        /// <see cref="SocketSignal"/> of the app's.
        /// </summary>
        public async Task<(Status Status, TcpSocket Socket)> AcceptAsync(ulong timeoutNanoseconds = 0, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            var status = _events.PrepareToAwait(_listener.Watch);
            if (status != Status.Ok)
                return (status, null);
            // What the connection will signal, whoever it is.
            var source = SignalHub.Add(isAlone: false, out status);
            if (source == null)
                return (status, null);
            TcpSocket socket = null;
            try
            {
                var wait = new SocketWait(_events, timeoutNanoseconds);
                while ((status = TryAccept(source, out socket)) == Status.WouldBlock && (status = await wait.NextAsync(token).ConfigureAwait(false)) == Status.Ok)
                {
                }

                return (status, socket);
            }
            finally
            {
                if (socket == null)
                    source.Close();
            }
        }

        /// <summary>No more come in. Those that were accepted stay.</summary>
        public void Close()
        {
            _listener.Close();
            _endpoint.Close();
            _events.Close();
        }

        private Status TryAccept(SocketSignal signal, bool isShared, out TcpSocket socket)
        {
            socket = null;
            var changed = signal.ForSocket(out var status);
            return status == Status.Ok ? TryAccept(changed, new SocketEvents(signal, isShared), out socket) : status;
        }

        private Status TryAccept(SignalSource source, out TcpSocket socket)
        {
            socket = null;
            var changed = source.ForSignalling(out var status);
            return status == Status.Ok ? TryAccept(changed, new SocketEvents(source), out socket) : status;
        }

        private Status TryAccept(Notification changed, SocketEvents events, out TcpSocket socket)
        {
            var status = _listener.Accept(changed, out var endpoint);
            changed.Close();
            socket = status == Status.Ok ? new TcpSocket(endpoint, events) : null;
            return status;
        }
    }
}
