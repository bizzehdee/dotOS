#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using DotOS.Abi;
using DotOS.Tls;
using DotOS.User.Runtime;

namespace DotOS.Api
{
    /// <summary>
    /// A connection that nobody on the way can read or change, with a server that has shown who it is (#93): TLS 1.3 over a <see cref="TcpSocket"/>. From
    /// <see cref="NetworkAccess.ConnectSecurely"/>. One may send while another receives. What ends in Async holds no thread while it waits (#253), and gives
    /// <see cref="Status.InvalidArgument"/> when the socket under it has a <see cref="SocketSignal"/> of the app's.
    /// </summary>
    public sealed class TlsStream
    {
        private const int PieceBytes = 64 * 1024;           // as much is encrypted before it is sent
        private const int ReceivedBytes = 16 * 1024;

        private readonly TcpSocket _socket;
        private readonly TlsClient _client;
        private readonly byte[] _received = new byte[ReceivedBytes];
        private Lock _lock = new Lock();                    // for everything below and in the client
        private bool _isClosed;

        private TlsStream(TcpSocket socket, TlsClient client)
        {
            _socket = socket;
            _client = client;
        }

        /// <summary>What the two sides speak inside, of what was offered; empty when the server did not say.</summary>
        public string Protocol => _client.Protocol;

        /// <summary>Why it does not go on, when a call gave anything but Ok.</summary>
        public TlsFailure Failure => _client.Failure;

        /// <summary>
        /// Puts TLS on an open connection. <see cref="Status.MissingRights"/> when the server's certificate is not believed, and <see cref="Status.DeviceError"/> when
        /// something else is wrong with what it sent: <paramref name="failure"/> says what. The connection is closed then.
        /// </summary>
        /// <param name="name">Whom it has to be with.</param>
        /// <param name="roots">Whose word counts for that.</param>
        /// <param name="unixSeconds">What time it is; with 0 no certificate is valid.</param>
        /// <param name="timeoutNanoseconds">0 for as long as it takes.</param>
        /// <param name="protocols">What can be spoken inside, best first, such as "http/1.1".</param>
        public static Status Open(TcpSocket socket, ServerName name, ITrustedRoots roots, long unixSeconds, ulong timeoutNanoseconds, out TlsStream? stream, out TlsFailure failure,
            params string[] protocols)
        {
            stream = null;
            failure = default;
            var client = TlsClient.Create(name, roots, unixSeconds, protocols);
            if (client == null)
            {
                socket.Close();
                return Status.InvalidArgument;
            }

            var made = new TlsStream(socket, client);
            var wait = socket.NewWait(timeoutNanoseconds);
            Status status;
            while ((status = made.TryOpen()) == Status.WouldBlock && (status = wait.Next()) == Status.Ok)
            {
            }

            wait.End();
            failure = client.Failure;
            if (status == Status.Ok)
                stream = made;
            else
                made.Close();
            return status;
        }

        /// <summary>
        /// The same, to await (#253). Keys are made and the certificate is checked in the pool, whose threads also ask <paramref name="roots"/>. When it is cancelled the
        /// connection is closed.
        /// </summary>
        public static async Task<(Status Status, TlsStream? Stream, TlsFailure Failure)> OpenAsync(TcpSocket socket, ServerName name, ITrustedRoots roots, long unixSeconds,
            ulong timeoutNanoseconds = 0, CancellationToken token = default, params string[] protocols)
        {
            TlsStream? made = null;
            var isOpen = false;
            try
            {
                var status = socket.Prepare(token);
                if (status != Status.Ok)
                    return (status, null, default);
                var wait = socket.NewWait(timeoutNanoseconds);
                var client = await Task.Run(() => TlsClient.Create(name, roots, unixSeconds, protocols)).ConfigureAwait(false);
                if (client == null)
                    return (Status.InvalidArgument, null, default);
                made = new TlsStream(socket, client);
                var opening = made;
                while ((status = await Task.Run(() => opening.TryOpen()).ConfigureAwait(false)) == Status.WouldBlock
                    && (status = await wait.NextAsync(token).ConfigureAwait(false)) == Status.Ok)
                {
                }

                isOpen = status == Status.Ok;
                return (status, isOpen ? made : null, client.Failure);
            }
            finally
            {
                if (!isOpen && made != null)
                    made.Close();
                else if (!isOpen)
                    socket.Close();
            }
        }

        /// <summary>Sends all of it. That it was sent does not mean that it has arrived.</summary>
        /// <param name="timeoutNanoseconds">0 for as long as it takes. After <see cref="Status.TimedOut"/> what is left goes with the next call.</param>
        /// <param name="sent">How much of it was taken, when the status is another than Ok.</param>
        public Status Send(ReadOnlySpan<byte> data, ulong timeoutNanoseconds, out int sent)
        {
            var wait = _socket.NewWait(timeoutNanoseconds);
            sent = 0;
            Status status;
            while ((status = TrySend(data, ref sent)) == Status.WouldBlock && (status = wait.Next()) == Status.Ok)
            {
            }

            wait.End();
            return status;
        }

        public Task<(Status Status, int Sent)> SendAsync(byte[] data, ulong timeoutNanoseconds = 0, CancellationToken token = default) =>
            SendAsync(data, 0, data.Length, timeoutNanoseconds, token);

        /// <summary>
        /// The same as <see cref="Send"/>, to await (#253). One at a time, and <paramref name="data"/> has to stay as it is until then. When it is cancelled nobody knows how much of
        /// it went, so that the connection is only good for <see cref="Close"/>.
        /// </summary>
        public async Task<(Status Status, int Sent)> SendAsync(byte[] data, int start, int length, ulong timeoutNanoseconds = 0, CancellationToken token = default)
        {
            var sent = 0;
            var status = _socket.Prepare(token);
            if (status != Status.Ok)
                return (status, sent);
            var wait = _socket.NewWait(timeoutNanoseconds);
            while ((status = TrySend(data.AsSpan(start, length), ref sent)) == Status.WouldBlock && (status = await wait.NextAsync(token).ConfigureAwait(false)) == Status.Ok)
            {
            }

            return (status, sent);
        }

        /// <summary>
        /// Gives what has come, and waits until something does. With Ok and nothing in <paramref name="received"/> the server has said that this was all. When the connection
        /// just ends, it is <see cref="Status.PeerDied"/>: somebody may have cut it off.
        /// </summary>
        /// <param name="timeoutNanoseconds">0 for as long as it takes.</param>
        public Status Receive(Span<byte> into, ulong timeoutNanoseconds, out int received)
        {
            var wait = _socket.NewWait(timeoutNanoseconds);
            Status status;
            while ((status = TryReceive(into, out received)) == Status.WouldBlock && (status = wait.Next()) == Status.Ok)
            {
            }

            wait.End();
            return status;
        }

        public Task<(Status Status, int Received)> ReceiveAsync(byte[] into, ulong timeoutNanoseconds = 0, CancellationToken token = default) =>
            ReceiveAsync(into, 0, into.Length, timeoutNanoseconds, token);

        /// <summary>The same as <see cref="Receive"/>, to await (#253). One at a time. When it is cancelled nothing is lost: what comes is there for the next one.</summary>
        public async Task<(Status Status, int Received)> ReceiveAsync(byte[] into, int start, int length, ulong timeoutNanoseconds = 0, CancellationToken token = default)
        {
            var received = 0;
            var status = _socket.Prepare(token);
            if (status != Status.Ok)
                return (status, received);
            var wait = _socket.NewWait(timeoutNanoseconds);
            while ((status = TryReceive(into.AsSpan(start, length), out received)) == Status.WouldBlock && (status = await wait.NextAsync(token).ConfigureAwait(false)) == Status.Ok)
            {
            }

            return (status, received);
        }

        /// <summary>Tells the server that nothing more comes. It can go on.</summary>
        public Status Finish(ulong timeoutNanoseconds)
        {
            var wait = _socket.NewWait(timeoutNanoseconds);
            Status status;
            while ((status = TryFinish()) == Status.WouldBlock && (status = wait.Next()) == Status.Ok)
            {
            }

            wait.End();
            return status;
        }

        /// <summary>The same, to await (#253). After it was cancelled it can be called again.</summary>
        public async Task<Status> FinishAsync(ulong timeoutNanoseconds = 0, CancellationToken token = default)
        {
            var status = _socket.Prepare(token);
            if (status != Status.Ok)
                return status;
            var wait = _socket.NewWait(timeoutNanoseconds);
            while ((status = TryFinish()) == Status.WouldBlock && (status = await wait.NextAsync(token).ConfigureAwait(false)) == Status.Ok)
            {
            }

            return status;
        }

        /// <summary>Ends it, and forgets the keys. What is awaited gives <see cref="Status.InvalidHandle"/>.</summary>
        public void Close()
        {
            _lock.Enter();
            var isFirst = !_isClosed;
            _isClosed = true;
            if (isFirst)
            {
                _client.Finish();
                // As much as goes at once: a server that does not read must not hold this up.
                if (_client.Outgoing.Length != 0)
                    _socket.TrySend(_client.Outgoing, out _);
                _client.Close();
            }

            _lock.Exit();
            if (isFirst)
                _socket.Close();
        }

        // None of these waits, so that one who sends, one who receives and one who closes never hold each other up for long. Status.WouldBlock when the socket has to
        // do something first.

        private Status TryOpen()
        {
            _lock.Enter();
            Status status;
            while (true)
            {
                status = !_isClosed && _client.State == TlsState.Failed ? Reason() : Flush();
                if (status != Status.Ok || _client.State != TlsState.Connecting)
                    break;
                status = Fill();
                if (status != Status.Ok)
                    break;
            }

            _lock.Exit();
            return status;
        }

        private Status TrySend(ReadOnlySpan<byte> data, ref int sent)
        {
            _lock.Enter();
            var status = _isClosed ? Status.InvalidHandle : _client.State == TlsState.Failed ? Reason() : Flush();
            while (status == Status.Ok && sent < data.Length)
            {
                var part = data.Slice(sent, Math.Min(PieceBytes, data.Length - sent));
                if (!_client.Write(part))
                {
                    status = _client.State == TlsState.Failed ? Reason() : Status.InvalidHandle;
                    break;
                }

                sent += part.Length;
                status = Flush();
            }

            _lock.Exit();
            return status;
        }

        private Status TryReceive(Span<byte> into, out int received)
        {
            received = 0;
            if (into.Length == 0)
                return Status.InvalidArgument;
            _lock.Enter();
            var status = _isClosed ? Status.InvalidHandle : Status.Ok;
            while (status == Status.Ok)
            {
                received = _client.Read(into);
                if (received != 0 || _client.HasEnded)
                    break;
                status = _client.State == TlsState.Failed ? Reason() : Fill();
                // An answer to new keys. Without room for it, it goes before what is sent next: the server may read only once it was read from.
                if (status == Status.Ok)
                    Flush();
            }

            _lock.Exit();
            return status;
        }

        private Status TryFinish()
        {
            _lock.Enter();
            _client.Finish();
            var status = Flush();
            if (status == Status.Ok)
                status = _socket.Finish();
            _lock.Exit();
            return status;
        }

        // What the client has for the server.
        private Status Flush()
        {
            var status = _isClosed ? Status.InvalidHandle : Status.Ok;
            while (status == Status.Ok && _client.Outgoing.Length != 0)
            {
                status = _socket.TrySend(_client.Outgoing, out var sent);
                _client.Sent(sent);
            }

            return status;
        }

        // The next bytes of the server's to the client, which may have failed after that.
        private Status Fill()
        {
            var status = _socket.TryReceive(_received, out var count);
            if (status != Status.Ok)
                return status;
            if (count == 0)
                _client.ReceiveEnd();
            else
                _client.Receive(_received.AsSpan(0, count));
            if (_client.State == TlsState.Failed && _client.Outgoing.Length != 0 && _socket.TrySend(_client.Outgoing, out var sent) == Status.Ok)
                _client.Sent(sent);                         // why
            return Status.Ok;
        }

        private Status Reason() => _client.Failure.Problem switch
        {
            TlsProblem.Certificate => Status.MissingRights,
            TlsProblem.OldVersion => Status.NotImplemented,
            TlsProblem.CutShort or TlsProblem.Refused => Status.PeerDied,
            _ => Status.DeviceError,
        };
    }

    /// <summary>How long several calls may take together.</summary>
    internal readonly struct TimeLimit
    {
        private readonly ulong _until;                      // 0 for no limit

        public TimeLimit(ulong nanoseconds)
        {
            var now = Clock.MonotonicNanoseconds;
            _until = nanoseconds == 0 || nanoseconds > ulong.MaxValue - now ? 0 : now + nanoseconds;
        }

        /// <summary>What is left, 0 for no limit; false when nothing is.</summary>
        public bool TryGet(out ulong nanoseconds)
        {
            nanoseconds = 0;
            if (_until == 0)
                return true;
            var now = Clock.MonotonicNanoseconds;
            if (now >= _until)
                return false;
            nanoseconds = _until - now;
            return true;
        }

        /// <summary>The part of it for one of so many that are still to have their turn.</summary>
        public bool TryGetShare(int turns, out ulong nanoseconds)
        {
            if (!TryGet(out nanoseconds))
                return false;
            if (nanoseconds != 0)
                nanoseconds = (nanoseconds / (ulong)turns) + 1;
            return true;
        }
    }
}
