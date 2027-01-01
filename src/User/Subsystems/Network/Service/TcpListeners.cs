#nullable enable
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.NetworkSubsystem
{
    /// <summary>The ports of TCP where programs let connections come in (#88).</summary>
    internal sealed class TcpListeners : ITcpListener
    {
        private const int MostListeners = 32;
        private const int MostOfOneApp = ListenPorts.Most;

        private readonly StackRunner _runner;
        private readonly TcpSockets _sockets;
        private readonly Sessions<Listener> _listeners;

        public TcpListeners(StackRunner runner, TcpSockets sockets, MintCapability mint)
        {
            _runner = runner;
            _sockets = sockets;
            _listeners = new Sessions<Listener>(MostListeners, MostOfOneApp, mint);
        }

        /// <summary>As <see cref="UdpSockets.Open"/>.</summary>
        public Status Open(IpAddress address, ref ushort port, Notification arrived, NetworkApp? app, out Endpoint capability)
        {
            capability = default;
            _runner.Enter();
            var tcp = _runner.Stack.Tcp;
            var status = Status.MissingRights;
            Listener? session = null;
            var listener = app != null && !app.MayListen(ListenPorts.Tcp, port) ? null
                : tcp.Listen(address, port, () => session?.Signal.Signal(INetwork.SignalBit), out status, app == null ? null : app.MayTalkTo);
            if (listener != null)
            {
                port = listener.Port;
                session = new Listener(tcp, listener, arrived, app);
                status = _listeners.TryAdd(session, out capability);
                if (status != Status.Ok)
                    session.End(isTakenAway: false);
            }

            _runner.Leave();
            if (status != Status.Ok)
                arrived.Close();
            return status;
        }

        /// <summary>With the lock held.</summary>
        public void SweepSometimes(ulong now) => _listeners.SweepSometimes(now);

        /// <summary>With the lock held.</summary>
        public void CloseAllOf(NetworkApp app) => _listeners.CloseAllOf(app);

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

        public Status Watch(Notification changed)
        {
            _runner.Enter();
            var status = _listeners.Watch(changed);
            _runner.Leave();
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

            public Listener(Tcp tcp, TcpListener port, Notification arrived, NetworkApp? app)
            {
                App = app;
                _tcp = tcp;
                Port = port;
                Signal = arrived;
            }

            public TcpListener Port { get; }

            public Notification Signal { get; set; }

            public NetworkApp? App { get; }

            public void End(bool isTakenAway) => _tcp.Close(Port);
        }
    }
}
