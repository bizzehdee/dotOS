#nullable enable
using System;
using DotOS.Abi;
using DotOS.Tls;
using DotOS.User.Runtime;

namespace DotOS.Api
{
    /// <summary>
    /// A connection that nobody on the way can read or change, with a server that has shown who it is (#93): TLS 1.3 over a <see cref="TcpSocket"/>. From
    /// <see cref="NetworkAccess.ConnectSecurely"/>. One thread at a time.
    /// </summary>
    public sealed class TlsStream
    {
        private const int PieceBytes = 64 * 1024;           // as much is encrypted before it is sent
        private const int ReceivedBytes = 16 * 1024;

        private readonly TcpSocket _socket;
        private readonly TlsClient _client;
        private readonly byte[] _received = new byte[ReceivedBytes];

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
            var limit = new TimeLimit(timeoutNanoseconds);
            var status = Status.Ok;
            while (status == Status.Ok && client.State == TlsState.Connecting)
            {
                status = made.Flush(limit);
                if (status == Status.Ok)
                    status = made.Fill(limit);
            }

            if (status == Status.Ok)
                status = made.Flush(limit);
            failure = client.Failure;
            if (status == Status.Ok)
                stream = made;
            else
                made.Close();
            return status;
        }

        /// <summary>Sends all of it. That it was sent does not mean that it has arrived.</summary>
        /// <param name="timeoutNanoseconds">0 for as long as it takes. After <see cref="Status.TimedOut"/> what is left goes with the next call.</param>
        /// <param name="sent">How much of it was taken, when the status is another than Ok.</param>
        public Status Send(ReadOnlySpan<byte> data, ulong timeoutNanoseconds, out int sent)
        {
            var limit = new TimeLimit(timeoutNanoseconds);
            sent = 0;
            var status = Flush(limit);
            while (status == Status.Ok && sent < data.Length)
            {
                var part = data.Slice(sent, Math.Min(PieceBytes, data.Length - sent));
                if (!_client.Write(part))
                    return _client.State == TlsState.Failed ? Reason() : Status.InvalidHandle;
                sent += part.Length;
                status = Flush(limit);
            }

            return status;
        }

        /// <summary>
        /// Gives what has come, and waits until something does. With Ok and nothing in <paramref name="received"/> the server has said that this was all. When the connection
        /// just ends, it is <see cref="Status.PeerDied"/>: somebody may have cut it off.
        /// </summary>
        /// <param name="timeoutNanoseconds">0 for as long as it takes.</param>
        public Status Receive(Span<byte> into, ulong timeoutNanoseconds, out int received)
        {
            received = 0;
            if (into.Length == 0)
                return Status.InvalidArgument;
            var limit = new TimeLimit(timeoutNanoseconds);
            while (true)
            {
                received = _client.Read(into);
                if (received != 0 || _client.HasEnded)
                    return Status.Ok;
                var status = _client.State == TlsState.Failed ? Reason() : Fill(limit);
                if (status == Status.Ok)
                    status = Flush(limit);                  // an answer to new keys
                if (status != Status.Ok && _client.Available == 0)
                    return status;
            }
        }

        /// <summary>Tells the server that nothing more comes. It can go on.</summary>
        public Status Finish(ulong timeoutNanoseconds)
        {
            _client.Finish();
            var status = Flush(new TimeLimit(timeoutNanoseconds));
            return status == Status.Ok ? _socket.Finish() : status;
        }

        /// <summary>Ends it, and forgets the keys.</summary>
        public void Close()
        {
            _client.Finish();
            // As much as goes at once: a server that does not read must not hold this up.
            if (_client.Outgoing.Length != 0)
                _socket.TrySend(_client.Outgoing, out _);
            _client.Close();
            _socket.Close();
        }

        private Status Flush(TimeLimit limit)
        {
            while (_client.Outgoing.Length != 0)
            {
                if (!limit.TryGet(out var left))
                    return Status.TimedOut;
                var status = _socket.Send(_client.Outgoing, left, out var sent);
                _client.Sent(sent);
                if (status != Status.Ok)
                    return status;
            }

            return Status.Ok;
        }

        // The next bytes of the server's to the client, which may have failed after that.
        private Status Fill(TimeLimit limit)
        {
            if (!limit.TryGet(out var left))
                return Status.TimedOut;
            var status = _socket.Receive(_received, left, out var count);
            if (status != Status.Ok)
                return status;
            if (count == 0)
                _client.ReceiveEnd();
            else
                _client.Receive(_received.AsSpan(0, count));
            if (_client.State != TlsState.Failed)
                return Status.Ok;
            if (_client.Outgoing.Length != 0 && _socket.TrySend(_client.Outgoing, out var sent) == Status.Ok)
                _client.Sent(sent);                         // why
            return Reason();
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
