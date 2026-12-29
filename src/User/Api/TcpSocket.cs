using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Api
{
    /// <summary>
    /// A connection of TCP (#90), from <see cref="NetworkAccess"/>. One thread may send while another receives. When it is broken every call says why:
    /// <see cref="Status.PeerDied"/> when the other side broke it off or the Network subsystem was restarted, <see cref="Status.TimedOut"/> when nobody
    /// answers, <see cref="Status.NotFound"/> when there is no way there. What goes over it can be read and changed on the way: only encryption protects it.
    /// </summary>
    public sealed class TcpSocket
    {
        /// <summary>How long nothing may come before <see cref="KeepAlive"/> asks, unless the app says otherwise.</summary>
        public const uint DefaultKeepAliveSeconds = 2 * 3600;

        private const int MostPages = ITcpSocket.MaxLongBytes / PageBuffer.PageBytes;

        private readonly Endpoint _endpoint;
        private readonly TcpSocketProxy _socket;
        private readonly SocketSignal _signal;
        private readonly bool _isShared;
        private PageBuffer _sending;
        private PageBuffer _receiving;
        private byte[] _left = Array.Empty<byte>();         // came with the last, and did not fit
        private int _leftAt;

        internal TcpSocket(Endpoint endpoint, SocketSignal signal, bool isShared)
        {
            _endpoint = endpoint;
            _socket = new TcpSocketProxy(endpoint);
            _signal = signal;
            _isShared = isShared;
        }

        /// <summary>Where it stands; the reason as the status when it is broken.</summary>
        public Status GetState(out TcpState state) => _socket.GetState(out state, out _, out _, out _, out _, out _, out _);

        /// <summary>Whom it is with.</summary>
        public Status GetPeer(out NetworkAddress address, out ushort port)
        {
            var status = _socket.GetState(out _, out _, out _, out _, out var high, out var low, out port);
            address = new NetworkAddress(high, low);
            return status;
        }

        /// <summary>Waits until it is open.</summary>
        /// <param name="timeoutNanoseconds">0 for as long as it takes, which is three minutes at most.</param>
        public Status WaitUntilOpen(ulong timeoutNanoseconds)
        {
            var wait = new SocketWait(_signal, _isShared, timeoutNanoseconds);
            Status status;
            TcpState state;
            while ((status = GetState(out state)) == Status.Ok && state == TcpState.Opening && (status = wait.Next()) == Status.Ok)
            {
            }

            wait.End();
            return status;
        }

        /// <summary>Sends as much as there is room for, without waiting; <see cref="Status.WouldBlock"/> when there is none.</summary>
        public Status TrySend(ReadOnlySpan<byte> data, out int sent)
        {
            Status status;
            uint taken;
            if (data.Length <= ITcpSocket.MaxShortBytes)
            {
                status = _socket.Send(data, out taken);
            }
            else
            {
                taken = 0;
                _sending ??= PageBuffer.Allocate(MostPages, out _);
                if (_sending == null)
                {
                    // Without memory for a buffer it still goes in small pieces.
                    status = _socket.Send(data.Slice(0, ITcpSocket.MaxShortBytes), out taken);
                }
                else
                {
                    var length = Math.Min(data.Length, _sending.Length);
                    status = _sending.Write(0, data.Slice(0, length));
                    var buffer = _sending.Detach();
                    var returned = default(MemoryObject);
                    if (status == Status.Ok)
                        status = _socket.SendLong((uint)length, buffer, out returned, out taken);
                    _sending = Back(buffer, returned);
                }
            }

            sent = (int)taken;
            return status;
        }

        /// <summary>Sends all of it. That it was sent does not mean that it has arrived.</summary>
        /// <param name="timeoutNanoseconds">0 for as long as it takes.</param>
        /// <param name="sent">How much of it was sent, when the status is another than <see cref="Status.Ok"/>.</param>
        public Status Send(ReadOnlySpan<byte> data, ulong timeoutNanoseconds, out int sent)
        {
            var wait = new SocketWait(_signal, _isShared, timeoutNanoseconds);
            var status = Status.Ok;
            sent = 0;
            while (sent < data.Length && status == Status.Ok)
            {
                status = TrySend(data.Slice(sent), out var part);
                sent += part;
                if (status == Status.WouldBlock)
                    status = wait.Next();
            }

            wait.End();
            return status;
        }

        /// <summary>
        /// Gives what has come, without waiting: <see cref="Status.WouldBlock"/> when nothing has. With <see cref="Status.Ok"/> and nothing in
        /// <paramref name="received"/> the other side has finished.
        /// </summary>
        public Status TryReceive(Span<byte> into, out int received)
        {
            received = 0;
            if (into.Length == 0)
                return Status.InvalidArgument;
            if (_leftAt < _left.Length)
            {
                received = TakeLeft(into);
                return Status.Ok;
            }

            var pages = Math.Min(into.Length / PageBuffer.PageBytes, MostPages);
            if (pages != 0 && (_receiving == null || _receiving.Length != pages * PageBuffer.PageBytes))
            {
                _receiving?.Close();
                _receiving = PageBuffer.Allocate(pages, out _);
            }

            Status status;
            if (pages == 0 || _receiving == null)
            {
                status = _socket.Receive(out _left);
                _leftAt = 0;
                if (status == Status.Ok)
                    received = TakeLeft(into);
                return status;
            }

            var buffer = _receiving.Detach();
            status = _socket.ReceiveLong(buffer, out var filled, out var length);
            _receiving = Back(buffer, filled);
            if (status != Status.Ok)
                return status;
            if (length > (uint)into.Length || (length != 0 && _receiving == null))
                return Status.DeviceError;
            received = (int)length;
            return length == 0 ? status : _receiving.Read(0, into.Slice(0, received));
        }

        /// <summary>The same, but waits until something comes or the other side finishes.</summary>
        /// <param name="timeoutNanoseconds">0 for as long as it takes.</param>
        public Status Receive(Span<byte> into, ulong timeoutNanoseconds, out int received)
        {
            var wait = new SocketWait(_signal, _isShared, timeoutNanoseconds);
            Status status;
            while ((status = TryReceive(into, out received)) == Status.WouldBlock && (status = wait.Next()) == Status.Ok)
            {
            }

            wait.End();
            return status;
        }

        /// <summary>Nothing more will be sent after what was. The other side can go on.</summary>
        public Status Finish() => _socket.Finish();

        /// <summary>Whether small pieces go at once instead of being gathered: for what somebody waits for.</summary>
        public Status SetPrompt(bool isPrompt) => _socket.SetPrompt(isPrompt);

        /// <summary>
        /// Asks the other side whether it is still there when nothing has come for <paramref name="idleSeconds"/>, 10 at the least; 0 for never, as it is at
        /// first. Without it a connection on which nobody sends can stay open for ever after the other side has vanished.
        /// </summary>
        public Status KeepAlive(uint idleSeconds = DefaultKeepAliveSeconds) => _socket.SetKeepAlive(idleSeconds);

        /// <summary>What was sent still goes out.</summary>
        public void Close()
        {
            _socket.Close();
            _endpoint.Close();
            _sending?.Close();
            _receiving?.Close();
            _sending = _receiving = null;
            if (!_isShared)
                _signal.Close();
        }

        // The buffer again: what came back, or what never left when the call failed.
        internal static PageBuffer Back(MemoryObject sent, MemoryObject returned)
        {
            var buffer = returned.IsValid ? returned : sent;
            var pages = PageBuffer.Open(buffer, out _);
            if (pages == null)
                buffer.Close();
            return pages;
        }

        private int TakeLeft(Span<byte> into)
        {
            var length = Math.Min(into.Length, _left.Length - _leftAt);
            _left.AsSpan(_leftAt, length).CopyTo(into);
            _leftAt += length;
            return length;
        }
    }
}
