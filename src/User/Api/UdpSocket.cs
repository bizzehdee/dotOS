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
    /// A socket of UDP (#90), from <see cref="NetworkAccess"/>. It gets messages only from an address and port that the app has sent one to, the last 32 of
    /// them; one of <see cref="NetworkAccess.ListenUdp(ushort, out UdpSocket)"/> also from others. Messages can be lost, come twice or in another order, and their sender can be forged. For one thread at a time.
    /// </summary>
    public sealed class UdpSocket
    {
        /// <summary>The longest message.</summary>
        public const int MaxBytes = IUdpSocket.MaxBytes;

        private const int MostPages = (MaxBytes / PageBuffer.PageBytes) + 1;

        private readonly Endpoint _endpoint;
        private readonly UdpSocketProxy _socket;
        private readonly SocketEvents _events;
        private PageBuffer _pages;

        internal UdpSocket(Endpoint endpoint, SocketEvents events)
        {
            _endpoint = endpoint;
            _socket = new UdpSocketProxy(endpoint);
            _events = events;
        }

        /// <summary><see cref="Status.NotFound"/> when there is no way there.</summary>
        public Status Send(NetworkAddress to, ushort port, ReadOnlySpan<byte> data)
        {
            if (data.Length <= IUdpSocket.MaxShortBytes)
                return _socket.Send(to.High, to.Low, port, data);
            if (data.Length > MaxBytes)
                return Status.InvalidArgument;
            if (!HasPages(out var status))
                return status;
            status = _pages.Write(0, data);
            var buffer = _pages.Detach();
            var returned = default(MemoryObject);
            if (status == Status.Ok)
                status = _socket.SendLong(to.High, to.Low, port, (uint)data.Length, buffer, out returned);
            _pages = TcpSocket.Back(buffer, returned);
            return status;
        }

        /// <summary>
        /// The next message, without waiting; <see cref="Status.WouldBlock"/> when there is none, and <see cref="Status.NoSpace"/>, with the message gone, when
        /// it is longer than <paramref name="into"/>.
        /// </summary>
        public Status TryReceive(Span<byte> into, out int received, out NetworkAddress from, out ushort port)
        {
            received = 0;
            var status = _socket.Receive(out var high, out var low, out port, out var data);
            if (status == Status.Ok)
            {
                from = new NetworkAddress(high, low);
                if (data.Length > into.Length)
                    return Status.NoSpace;
                data.AsSpan().CopyTo(into);
                received = data.Length;
                return status;
            }

            from = default;
            if (status != Status.NoSpace || !HasPages(out status))
                return status;
            var buffer = _pages.Detach();
            status = _socket.ReceiveLong(buffer, out var filled, out high, out low, out port, out var length);
            _pages = TcpSocket.Back(buffer, filled);
            if (status != Status.Ok)
                return status;
            from = new NetworkAddress(high, low);
            if (length > (uint)into.Length)
                return Status.NoSpace;
            if (_pages == null)
                return Status.QuotaExceeded;                // the message went with the buffer
            received = (int)length;
            return _pages.Read(0, into.Slice(0, received));
        }

        /// <summary>The same, but waits for one.</summary>
        /// <param name="timeoutNanoseconds">0 for as long as it takes.</param>
        public Status Receive(Span<byte> into, ulong timeoutNanoseconds, out int received, out NetworkAddress from, out ushort port)
        {
            var wait = new SocketWait(_events, timeoutNanoseconds);
            Status status;
            while ((status = TryReceive(into, out received, out from, out port)) == Status.WouldBlock && (status = wait.Next()) == Status.Ok)
            {
            }

            wait.End();
            return status;
        }

        /// <summary>
        /// The same, to await (#251). When it is cancelled nothing is lost. <see cref="Status.InvalidArgument"/> for a socket with a <see cref="SocketSignal"/> of the app's.
        /// </summary>
        public async Task<(Status Status, int Received, NetworkAddress From, ushort Port)> ReceiveAsync(byte[] into, ulong timeoutNanoseconds = 0, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            var received = 0;
            var from = default(NetworkAddress);
            ushort port = 0;
            var status = _events.PrepareToAwait(_socket.Watch);
            if (status != Status.Ok)
                return (status, received, from, port);
            var wait = new SocketWait(_events, timeoutNanoseconds);
            while ((status = TryReceive(into, out received, out from, out port)) == Status.WouldBlock && (status = await wait.NextAsync(token).ConfigureAwait(false)) == Status.Ok)
            {
            }

            return (status, received, from, port);
        }

        public void Close()
        {
            _socket.Close();
            _endpoint.Close();
            _pages?.Close();
            _pages = null;
            _events.Close();
        }

        private bool HasPages(out Status status)
        {
            status = Status.Ok;
            _pages ??= PageBuffer.Allocate(MostPages, out status);
            return _pages != null;
        }
    }
}
