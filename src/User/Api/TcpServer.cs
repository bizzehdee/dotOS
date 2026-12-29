using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.Api
{
    /// <summary>
    /// A port where others connect to the app (#91), from <see cref="NetworkAccess.ListenTcp(ushort, out TcpServer)"/>. Only those come in whom the manifest's
    /// <c>network</c> names. <see cref="Status.PeerDied"/> when the owner blocked the app or the Network subsystem was restarted.
    /// </summary>
    public sealed class TcpServer
    {
        private readonly Endpoint _endpoint;
        private readonly TcpListenerProxy _listener;
        private readonly SocketSignal _signal;
        private readonly bool _isShared;

        internal TcpServer(Endpoint endpoint, SocketSignal signal, bool isShared)
        {
            _endpoint = endpoint;
            _listener = new TcpListenerProxy(endpoint);
            _signal = signal;
            _isShared = isShared;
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
            var wait = new SocketWait(_signal, _isShared, timeoutNanoseconds);
            Status status;
            while ((status = TryAccept(out socket)) == Status.WouldBlock && (status = wait.Next()) == Status.Ok)
            {
            }

            wait.End();
            return status;
        }

        /// <summary>No more come in. Those that were accepted stay.</summary>
        public void Close()
        {
            _listener.Close();
            _endpoint.Close();
            if (!_isShared)
                _signal.Close();
        }

        private Status TryAccept(SocketSignal signal, bool isShared, out TcpSocket socket)
        {
            socket = null;
            var changed = signal.ForSocket(out var status);
            if (status != Status.Ok)
                return status;
            status = _listener.Accept(changed, out var endpoint);
            changed.Close();
            if (status == Status.Ok)
                socket = new TcpSocket(endpoint, signal, isShared);
            return status;
        }
    }
}
