#nullable enable
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>The ports of TCP where programs let connections come in (#88).</summary>
    internal sealed class TcpListeners : ITcpListener
    {
        private const int MostListeners = 32;

        private readonly StackRunner _runner;
        private readonly TcpSockets _sockets;
        private readonly Sessions<Listener> _listeners;

        public TcpListeners(StackRunner runner, TcpSockets sockets, MintCapability mint)
        {
            _runner = runner;
            _sockets = sockets;
            _listeners = new Sessions<Listener>(MostListeners, 0, mint);
        }

        /// <summary>As <see cref="UdpSockets.Open"/>.</summary>
        public Status Open(IpAddress address, ref ushort port, Notification arrived, out Endpoint capability)
        {
            capability = default;
            _runner.Enter();
            var tcp = _runner.Stack.Tcp;
            var listener = tcp.Listen(address, port, () => arrived.Signal(INetwork.SignalBit), out var status);
            if (listener != null)
            {
                port = listener.Port;
                var session = new Listener(tcp, listener, arrived);
                status = _listeners.TryAdd(session, out capability);
                if (status != Status.Ok)
                    session.End();
            }

            _runner.Leave();
            if (status != Status.Ok)
                arrived.Close();
            return status;
        }

        /// <summary>With the lock held.</summary>
        public void SweepSometimes(ulong now) => _listeners.SweepSometimes(now);

        public Status Accept(Notification changed, out Endpoint socket)
        {
            socket = default;
            _runner.Enter();
            var status = _listeners.Find(out var listener);
            if (listener != null)
                status = listener.Port.Take() is { } connection ? _sockets.Add(connection, changed, listener.App, out socket) : Status.WouldBlock;
            _runner.Leave();
            if (status == Status.Ok)
                IpcServer.ReleaseAfterReply(socket.Handle);
            else
                changed.Close();
            return status;
        }

        public Status Close()
        {
            _runner.Enter();
            var status = _listeners.Close();
            _runner.Leave();
            return status;
        }

        private sealed class Listener : ISession
        {
            private readonly Tcp _tcp;

            public Listener(Tcp tcp, TcpListener port, Notification arrived)
            {
                _tcp = tcp;
                Port = port;
                Signal = arrived;
            }

            public TcpListener Port { get; }

            public Notification Signal { get; }

            public ulong App => 0;

            public void End() => _tcp.Close(Port);
        }
    }
}
