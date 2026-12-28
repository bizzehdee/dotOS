#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>A capability to an endpoint, by whose badge its caller is known.</summary>
    internal delegate Endpoint MintCapability(ulong badge, out Status status);

    /// <summary>
    /// The sockets of UDP (#88), on an endpoint of their own: each caller's badge names its socket. The endpoint goes with this process, so a
    /// socket of an earlier Network subsystem reaches nobody.
    /// </summary>
    internal sealed class UdpSockets : IUdpSocket
    {
        private const ulong SweepNanoseconds = 5 * StackState.Second;

        private readonly StackRunner _runner;
        private readonly MintCapability _mint;
        private readonly Dictionary<ulong, Socket> _sockets = new Dictionary<ulong, Socket>();
        private ulong _last;
        private ulong _sweepsAt;

        public UdpSockets(StackRunner runner, MintCapability mint)
        {
            _runner = runner;
            _mint = mint;
        }

        /// <summary>A new socket, whose capability the caller of this method's caller gets. It has <paramref name="arrived"/> from now on whatever happens.</summary>
        public Status Open(IpAddress address, ref ushort port, Notification arrived, out Endpoint capability)
        {
            capability = default;
            var socket = new Socket(arrived);
            _runner.Enter();
            var status = _runner.Stack.Udp.Open(address, ref port, socket.Inbox);
            if (status == Status.Ok)
            {
                capability = _mint(++_last, out status);
                if (status == Status.Ok)
                {
                    socket.Port = port;
                    socket.Address = address;
                    _sockets.Add(_last, socket);
                }
                else
                {
                    _runner.Stack.Udp.Close(socket.Inbox);
                }
            }

            _runner.Leave();
            if (status != Status.Ok)
                arrived.Close();
            return status;
        }

        /// <summary>Now and then closes the sockets whose owners are gone; with the lock held.</summary>
        public void SweepSometimes(ulong now)
        {
            if (now < _sweepsAt)
                return;
            _sweepsAt = now + SweepNanoseconds;
            var gone = new List<ulong>();
            foreach (var each in _sockets)
            {
                if (each.Value.Arrived.Signal(0) != Status.Ok)
                    gone.Add(each.Key);
            }

            foreach (var badge in gone)
                Remove(badge);
        }

        public Status Send(ulong high, ulong low, ushort port, ReadOnlySpan<byte> data)
        {
            var status = Enter(out var socket);
            if (status == Status.Ok)
                status = _runner.Stack.Udp.Send(socket!.Address, socket.Port, new IpAddress(high, low), port, data);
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

        public Status Close()
        {
            var status = Enter(out _);
            if (status == Status.Ok)
                Remove(IpcServer.CallerBadge);
            _runner.Leave();
            return status;
        }

        // The caller's, with the lock held either way.
        private Status Enter(out Socket? socket)
        {
            _runner.Enter();
            return _sockets.TryGetValue(IpcServer.CallerBadge, out socket) ? Status.Ok : Status.PeerDied;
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

        private void Remove(ulong badge)
        {
            if (!_sockets.TryGetValue(badge, out var socket))
                return;
            _sockets.Remove(badge);
            _runner.Stack.Udp.Close(socket.Inbox);
            socket.Arrived.Close();
        }

        private sealed class Socket
        {
            public Socket(Notification arrived)
            {
                Arrived = arrived;
                Inbox = new UdpInbox(() => arrived.Signal(INetwork.SignalBit));
            }

            public Notification Arrived { get; }

            public UdpInbox Inbox { get; }

            public IpAddress Address { get; set; }

            public ushort Port { get; set; }
        }
    }
}
