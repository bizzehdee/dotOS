using System;
using System.Threading;
using System.Threading.Tasks;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Api
{
    /// <summary>
    /// A connection of TCP (#90), from <see cref="NetworkAccess"/>. One thread may send while another receives. When it is broken every call says why:
    /// <see cref="Status.PeerDied"/> when the other side broke it off or the Network subsystem was restarted, <see cref="Status.TimedOut"/> when nobody
    /// answers, <see cref="Status.NotFound"/> when there is no way there. What ends in Async holds no thread while it waits (#251), and gives
    /// <see cref="Status.InvalidArgument"/> for a socket with a <see cref="SocketSignal"/> of the app's. What goes over it can be read and changed on the way: only encryption protects it.
    /// </summary>
    public sealed class TcpSocket
    {
        /// <summary>How long nothing may come before <see cref="KeepAlive"/> asks, unless the app says otherwise.</summary>
        public const uint DefaultKeepAliveSeconds = 2 * 3600;

        private const int MostPages = ITcpSocket.MaxLongBytes / PageBuffer.PageBytes;

        private readonly Endpoint _endpoint;
        private readonly TcpSocketProxy _socket;
        private readonly SocketEvents _events;
        private PageBuffer _sending;
        private PageBuffer _receiving;
        private byte[] _left = Array.Empty<byte>();         // came with the last, and did not fit
        private int _leftAt;

        internal TcpSocket(Endpoint endpoint, SocketEvents events)
        {
            _endpoint = endpoint;
            _socket = new TcpSocketProxy(endpoint);
            _events = events;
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
            var wait = new SocketWait(_events, timeoutNanoseconds);
            Status status;
            TcpState state;
            while ((status = GetState(out state)) == Status.Ok && state == TcpState.Opening && (status = wait.Next()) == Status.Ok)
            {
            }

            wait.End();
            return status;
        }

        /// <summary>The same, to await. When it is cancelled the connection stays.</summary>
        public async Task<Status> WaitUntilOpenAsync(ulong timeoutNanoseconds = 0, CancellationToken token = default)
        {
            var status = Prepare(token);
            if (status != Status.Ok)
                return status;
            var wait = new SocketWait(_events, timeoutNanoseconds);
            TcpState state;
            while ((status = GetState(out state)) == Status.Ok && state == TcpState.Opening && (status = await wait.NextAsync(token).ConfigureAwait(false)) == Status.Ok)
            {
            }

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
            var wait = new SocketWait(_events, timeoutNanoseconds);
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

        public Task<(Status Status, int Sent)> SendAsync(byte[] data, ulong timeoutNanoseconds = 0, CancellationToken token = default) =>
            SendAsync(data, 0, data.Length, timeoutNanoseconds, token);

        /// <summary>
        /// The same as <see cref="Send"/>, to await. One at a time, and <paramref name="data"/> has to stay as it is until then. When it is cancelled a part may have been sent, so
        /// that the connection is only good for <see cref="Close"/>.
        /// </summary>
        public async Task<(Status Status, int Sent)> SendAsync(byte[] data, int start, int length, ulong timeoutNanoseconds = 0, CancellationToken token = default)
        {
            var sent = 0;
            var status = Prepare(token);
            if (status != Status.Ok)
                return (status, sent);
            var wait = new SocketWait(_events, timeoutNanoseconds);
            while (sent < length && status == Status.Ok)
            {
                status = TrySend(data.AsSpan(start, length).Slice(sent), out var part);
                sent += part;
                if (status == Status.WouldBlock)
                    status = await wait.NextAsync(token).ConfigureAwait(false);
            }

            return (status, sent);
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
            var wait = new SocketWait(_events, timeoutNanoseconds);
            Status status;
            while ((status = TryReceive(into, out received)) == Status.WouldBlock && (status = wait.Next()) == Status.Ok)
            {
            }

            wait.End();
            return status;
        }

        public Task<(Status Status, int Received)> ReceiveAsync(byte[] into, ulong timeoutNanoseconds = 0, CancellationToken token = default) =>
            ReceiveAsync(into, 0, into.Length, timeoutNanoseconds, token);

        /// <summary>The same as <see cref="Receive"/>, to await. One at a time. When it is cancelled nothing is lost: what comes is there for the next one.</summary>
        public async Task<(Status Status, int Received)> ReceiveAsync(byte[] into, int start, int length, ulong timeoutNanoseconds = 0, CancellationToken token = default)
        {
            var received = 0;
            var status = Prepare(token);
            if (status != Status.Ok)
                return (status, received);
            var wait = new SocketWait(_events, timeoutNanoseconds);
            while ((status = TryReceive(into.AsSpan(start, length), out received)) == Status.WouldBlock && (status = await wait.NextAsync(token).ConfigureAwait(false)) == Status.Ok)
            {
            }

            return (status, received);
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
            _events.Close();
        }

        /// <summary>For who waits between tries of its own: <see cref="TlsStream"/>.</summary>
        internal SocketWait NewWait(ulong timeoutNanoseconds) => new SocketWait(_events, timeoutNanoseconds);

        /// <summary>Before the first <see cref="SocketWait.NextAsync"/>.</summary>
        internal Status Prepare(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return _events.PrepareToAwait(_socket.Watch);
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
