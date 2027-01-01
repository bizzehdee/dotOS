#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.NetworkSubsystem
{
    /// <summary>The connections of TCP that programs have (#88).</summary>
    internal sealed class TcpSockets : ITcpSocket
    {
        private const int MostSockets = 128;
        private const int MostOfOneApp = 16;                // their data takes up to 8 of the 12 MiB for all

        private readonly StackRunner _runner;
        private readonly Sessions<Socket> _sockets;

        // Between a program's memory and the stack; used under the lock.
        private readonly byte[] _copy = new byte[ITcpSocket.MaxLongBytes];

        public TcpSockets(StackRunner runner, MintCapability mint)
        {
            _runner = runner;
            _sockets = new Sessions<Socket>(MostSockets, MostOfOneApp, mint);
        }

        /// <summary>A new connection, whose capability the caller of this method's caller gets. It has <paramref name="changed"/> from now on whatever happens.</summary>
        /// <param name="app">As <see cref="ISession.App"/>.</param>
        public Status Open(IpAddress address, ushort port, Notification changed, NetworkApp? app, out Endpoint capability)
        {
            capability = default;
            _runner.Enter();
            var status = Status.MissingRights;
            var connection = app != null && !app.MayTalkTo(address) ? null : _runner.Stack.Connect(address, port, _runner.Now, out status);
            if (connection != null)
                status = Add(connection, changed, app, out capability);
            _runner.Leave();
            if (status != Status.Ok)
                changed.Close();
            return status;
        }

        /// <summary>Gives a connection to a program, or ends it when that cannot be; with the lock held.</summary>
        public Status Add(TcpConnection connection, Notification changed, NetworkApp? app, out Endpoint capability)
        {
            var socket = new Socket(_runner.Stack.Tcp, connection, changed, app);
            var status = _sockets.TryAdd(socket, out capability);
            if (status != Status.Ok)
            {
                socket.End(isTakenAway: false);
                return status;
            }

            connection.Changed = events => socket.Signal.Signal((ulong)events);
            return status;
        }

        /// <summary>With the lock held.</summary>
        public void SweepSometimes(ulong now) => _sockets.SweepSometimes(now);

        /// <summary>With the lock held.</summary>
        public void CloseAllOf(NetworkApp app) => _sockets.CloseAllOf(app);

        public Status GetState(out TcpState state, out ulong ownHigh, out ulong ownLow, out ushort ownPort, out ulong high, out ulong low, out ushort port)
        {
            state = TcpState.Broken;
            ownHigh = ownLow = high = low = 0;
            ownPort = port = 0;
            var status = Enter(out var connection);
            if (connection != null)
            {
                var key = connection.Key;
                ownHigh = key.Local.High;
                ownLow = key.Local.Low;
                ownPort = key.LocalPort;
                high = key.Remote.High;
                low = key.Remote.Low;
                port = key.RemotePort;
                state = connection.Failure != Status.Ok ? TcpState.Broken : connection.IsEnded ? TcpState.Finished : connection.IsOpening ? TcpState.Opening : TcpState.Open;
                status = connection.Failure;
            }

            _runner.Leave();
            return status;
        }

        public Status Send(ReadOnlySpan<byte> data, out uint taken)
        {
            var status = Enter(out var connection);
            taken = connection == null ? 0 : (uint)connection.Write(data);
            if (connection != null)
                status = SendStatus(connection, taken, data.Length);
            _runner.Leave();
            return status;
        }

        public Status Receive(out byte[] data)
        {
            data = Array.Empty<byte>();
            var status = Enter(out var connection);
            if (connection != null)
            {
                var length = connection.Read(_copy.AsSpan(0, ITcpSocket.MaxShortBytes));
                data = _copy.AsSpan(0, length).ToArray();
                status = ReceiveStatus(connection, length);
            }

            _runner.Leave();
            return status;
        }

        public Status SendLong(uint length, MemoryObject buffer, out MemoryObject returned, out uint taken)
        {
            taken = 0;
            returned = buffer;
            var pages = PageBuffer.Open(buffer, out var status);
            if (pages == null)
                return status;
            if (length > ITcpSocket.MaxLongBytes || length > (uint)pages.Length)
            {
                returned = pages.Detach();
                return Status.InvalidArgument;
            }

            status = Enter(out var connection);
            if (connection != null)
            {
                var data = _copy.AsSpan(0, (int)length);
                pages.Read(0, data);
                taken = (uint)connection.Write(data);
                status = SendStatus(connection, taken, data.Length);
            }

            _runner.Leave();
            returned = pages.Detach();
            return status;
        }

        public Status ReceiveLong(MemoryObject buffer, out MemoryObject filled, out uint length)
        {
            length = 0;
            filled = buffer;
            var pages = PageBuffer.Open(buffer, out var status);
            if (pages == null)
                return status;
            status = Enter(out var connection);
            if (connection != null)
            {
                var data = _copy.AsSpan(0, Math.Min(pages.Length, _copy.Length));
                length = (uint)connection.Read(data);
                pages.Write(0, data.Slice(0, (int)length));
                status = ReceiveStatus(connection, (int)length);
            }

            _runner.Leave();
            filled = pages.Detach();
            return status;
        }

        public Status Finish()
        {
            var status = Enter(out var connection);
            if (connection != null)
            {
                connection.Finish();
                _runner.Stack.Tcp.Touch(connection);
            }

            _runner.Leave();
            return status;
        }

        public Status SetPrompt(bool isPrompt)
        {
            var status = Enter(out var connection);
            if (connection != null)
                connection.IsPrompt = isPrompt;
            _runner.Leave();
            return status;
        }

        public Status SetKeepAlive(uint idleSeconds)
        {
            if (idleSeconds != 0 && idleSeconds is < ITcpSocket.MinKeepAliveSeconds or > ITcpSocket.MaxKeepAliveSeconds)
                return Status.InvalidArgument;
            var status = Enter(out var connection);
            if (connection != null)
                connection.KeepAlive = idleSeconds * StackState.Second;
            _runner.Leave();
            return status;
        }

        public Status Watch(Notification changed)
        {
            _runner.Enter();
            var status = _sockets.Watch(changed);
            _runner.Leave();
            return status;
        }

        public Status Close()
        {
            _runner.Enter();
            var status = _sockets.Close();
            _runner.Leave();
            return status;
        }

        private static Status SendStatus(TcpConnection connection, uint taken, int length)
        {
            if (connection.Failure != Status.Ok)
                return connection.Failure;
            if (taken != 0 || length == 0)
                return Status.Ok;
            return connection.IsFinishing ? Status.InvalidArgument : Status.WouldBlock;
        }

        private static Status ReceiveStatus(TcpConnection connection, int length)
        {
            if (length != 0 || (connection.Failure == Status.Ok && (connection.IsReceivingDone || connection.IsEnded)))
                return Status.Ok;
            return connection.Failure != Status.Ok ? connection.Failure : Status.WouldBlock;
        }

        // The caller's, with the lock held either way.
        private Status Enter(out TcpConnection? connection)
        {
            _runner.Enter();
            var status = _sockets.Find(out var socket);
            connection = socket?.Connection;
            return status;
        }

        private sealed class Socket : ISession
        {
            private readonly Tcp _tcp;

            public Socket(Tcp tcp, TcpConnection connection, Notification changed, NetworkApp? app)
            {
                App = app;
                _tcp = tcp;
                Connection = connection;
                Signal = changed;
            }

            public TcpConnection Connection { get; }

            public Notification Signal { get; set; }

            public NetworkApp? App { get; }

            public void End(bool isTakenAway)
            {
                Connection.Changed = null;
                if (isTakenAway)
                    Connection.Abort();
                else
                    Connection.Abandon();
                _tcp.Touch(Connection);
            }
        }
    }
}
