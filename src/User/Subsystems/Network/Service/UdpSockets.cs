#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.NetworkSubsystem
{
    /// <summary>The sockets of UDP (#88).</summary>
    internal sealed class UdpSockets : IUdpSocket
    {
        private const int MostSockets = 64;
        private const int MostOfOneApp = 8;

        private readonly StackRunner _runner;
        private readonly Sessions<Socket> _sockets;

        public UdpSockets(StackRunner runner, MintCapability mint)
        {
            _runner = runner;
            _sockets = new Sessions<Socket>(MostSockets, MostOfOneApp, mint);
        }

        /// <summary>A new socket, whose capability the caller of this method's caller gets. It has <paramref name="arrived"/> from now on whatever happens.</summary>
        /// <param name="app">As <see cref="ISession.App"/>; an app hears only from whom it may talk to, and without a port of its own only from whom it wrote to.</param>
        public Status Open(IpAddress address, ref ushort port, Notification arrived, NetworkApp? app, out Endpoint capability)
        {
            capability = default;
            var socket = new Socket(_runner.Stack.Udp, arrived, address, app, port == 0);
            _runner.Enter();
            var status = app != null && port != 0 && !app.MayListen(ListenPorts.Udp, port) ? Status.MissingRights : _runner.Stack.Udp.Open(address, ref port, socket.Inbox);
            if (status == Status.Ok)
            {
                socket.Port = port;
                status = _sockets.TryAdd(socket, out capability);
                if (status != Status.Ok)
                    socket.End(isTakenAway: false);
            }

            _runner.Leave();
            if (status != Status.Ok)
                arrived.Close();
            return status;
        }

        /// <summary>With the lock held.</summary>
        public void SweepSometimes(ulong now) => _sockets.SweepSometimes(now);

        /// <summary>With the lock held.</summary>
        public void CloseAllOf(NetworkApp app) => _sockets.CloseAllOf(app);

        public Status Send(ulong high, ulong low, ushort port, ReadOnlySpan<byte> data)
        {
            var status = Enter(out var socket);
            if (status == Status.Ok && socket!.App is { } app && !app.MayTalkTo(new IpAddress(high, low)))
                status = Status.MissingRights;
            if (status == Status.Ok)
            {
                // First, as an answer from this machine itself may be there at once.
                socket!.Peers?.Add(new IpAddress(high, low), port);
                status = _runner.Stack.Udp.Send(socket.Address, socket.Port, new IpAddress(high, low), port, data);
            }

            _runner.Leave();
            return status;
        }

        public Status Receive(out ulong high, out ulong low, out ushort port, out byte[] data)
        {
            data = Array.Empty<byte>();
            var status = Peek(out high, out low, out port, out var message, out var socket);
            if (status == Status.Ok && message!.Data.Length > IUdpSocket.MaxShortBytes)
                status = Status.NoSpace;
            if (status == Status.Ok)
            {
                data = message!.Data.ToArray();
                socket!.Inbox.RemoveNext();
            }

            _runner.Leave();
            return status;
        }

        public Status SendLong(ulong high, ulong low, ushort port, uint length, MemoryObject buffer, out MemoryObject returned)
        {
            returned = default;
            var pages = PageBuffer.Open(buffer, out var status);
            if (pages == null)
            {
                returned = buffer;
                return status;
            }

            if (length > IUdpSocket.MaxBytes || length > (uint)pages.Length)
            {
                returned = pages.Detach();
                return Status.InvalidArgument;
            }

            // A copy, so that nobody changes it after its checksum was made.
            var data = new byte[IUdpSocket.MaxBytes];
            pages.Read(0, data.AsSpan(0, (int)length));
            returned = pages.Detach();
            return Send(high, low, port, data.AsSpan(0, (int)length));
        }

        public Status ReceiveLong(MemoryObject buffer, out MemoryObject filled, out ulong high, out ulong low, out ushort port, out uint length)
        {
            high = low = 0;
            port = 0;
            length = 0;
            var pages = PageBuffer.Open(buffer, out var status);
            if (pages == null)
            {
                filled = buffer;
                return status;
            }

            status = Peek(out high, out low, out port, out var message, out var socket);
            if (status == Status.Ok && message!.Data.Length > pages.Length)
                status = Status.NoSpace;
            if (status == Status.Ok)
            {
                length = (uint)message!.Data.Length;
                pages.Write(0, message.Data);
                socket!.Inbox.RemoveNext();
            }

            _runner.Leave();
            filled = pages.Detach();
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

        // The caller's, with the lock held either way.
        private Status Enter(out Socket? socket)
        {
            _runner.Enter();
            return _sockets.Find(out socket);
        }

        private Status Peek(out ulong high, out ulong low, out ushort port, out UdpMessage? message, out Socket? socket)
        {
            high = low = 0;
            port = 0;
            message = null;
            var status = Enter(out socket);
            if (status != Status.Ok)
                return status;
            message = socket!.Inbox.Next;
            if (message == null)
                return Status.WouldBlock;
            high = message.Source.High;
            low = message.Source.Low;
            port = message.Port;
            return Status.Ok;
        }

        private sealed class Socket : ISession
        {
            private readonly Udp _udp;

            public Socket(Udp udp, Notification arrived, IpAddress address, NetworkApp? app, bool isPrivate)
            {
                _udp = udp;
                Signal = arrived;
                Address = address;
                App = app;
                Peers = app == null || !isPrivate ? null : new UdpPeers();
                Inbox = new UdpInbox(() => Signal.Signal(INetwork.SignalBit), app == null ? null : (from, port) => app.MayTalkTo(from) && (Peers == null || Peers.Has(from, port)));
            }

            public Notification Signal { get; set; }

            public NetworkApp? App { get; }

            /// <summary>Null when anybody can write to it.</summary>
            public UdpPeers? Peers { get; }

            public UdpInbox Inbox { get; }

            public IpAddress Address { get; }

            public ushort Port { get; set; }

            public void End(bool isTakenAway) => _udp.Close(Inbox);
        }
    }
}
