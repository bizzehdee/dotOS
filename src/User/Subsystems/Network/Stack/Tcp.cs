#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>The connections of TCP and the ports where they come in. What a connection has to send goes out when all that arrived was looked at.</summary>
    internal sealed class Tcp : ITransport
    {
        public const byte Protocol = 6;

        private const int MostConnections = 256;
        private const int MostAnswering = 64;               // of them, that strangers began
        private const int MostListeners = 64;
        private const int FirstRandomPort = 49152;
        private const int RandomPorts = 65536 - FirstRandomPort;

        private readonly StackState _state;
        private readonly Ip _ip;
        private readonly TcpWriter _writer;
        private readonly ChunkPool _chunks = new ChunkPool();
        private readonly ConnectionSecret _secret;
        private readonly ErrorBudget _refusals;
        private readonly Dictionary<TcpKey, TcpConnection> _byKey = new Dictionary<TcpKey, TcpConnection>();
        private readonly List<TcpConnection> _connections = new List<TcpConnection>();      // the oldest first
        private readonly List<TcpListener> _listeners = new List<TcpListener>();

        // Those that something happened to.
        private readonly List<TcpConnection> _touched = new List<TcpConnection>();

        public Tcp(StackState state, Ip ip)
        {
            _state = state;
            _ip = ip;
            _writer = new TcpWriter(ip);
            _secret = new ConnectionSecret(state);
            _refusals = new ErrorBudget(state);
        }

        public int Count => _connections.Count;

        /// <summary>Pieces of memory that connections have.</summary>
        public int ChunksInUse => _chunks.InUse;

        /// <summary>Opens a connection; it is open or has failed when it says that it changed.</summary>
        /// <returns>Null with <see cref="Status.NotFound"/> when there is no way there, or <see cref="Status.QuotaExceeded"/> when there are too many.</returns>
        public TcpConnection? Connect(IpAddress destination, ushort port, out Status status)
        {
            status = Status.InvalidArgument;
            if (port == 0 || destination.IsUnspecified || destination.IsMulticast)
                return null;
            status = Status.NotFound;
            if (!_ip.TryFindSource(destination, out var source) || _ip.MtuTo(destination) == 0)
                return null;
            status = Status.QuotaExceeded;
            if (!TryMakeRoom())
                return null;
            TcpKey key;
            do
                key = new TcpKey(source, (ushort)(FirstRandomPort + (int)(_state.Random() % RandomPorts)), destination, port);
            while (_byKey.ContainsKey(key) || IsListening(key.LocalPort));
            var connection = Add(key, null);
            connection.Open();
            status = Status.Ok;
            return connection;
        }

        /// <param name="port">0 for a random one.</param>
        /// <param name="isWelcome">As <see cref="TcpListener"/> has it.</param>
        /// <returns>Null with <see cref="Status.AlreadyExists"/> when another has the port, or <see cref="Status.QuotaExceeded"/> when there are too many.</returns>
        public TcpListener? Listen(IpAddress address, ushort port, Action arrived, out Status status, Func<IpAddress, bool>? isWelcome = null)
        {
            status = Status.NotFound;
            if (!address.IsUnspecified && !address.IsLoopback && !_state.IsOwn(address))
                return null;
            status = Status.QuotaExceeded;
            if (_listeners.Count == MostListeners)
                return null;
            status = Status.AlreadyExists;
            if (port != 0 && IsListening(port))
                return null;
            while (port == 0)
            {
                var chosen = (ushort)(FirstRandomPort + (int)(_state.Random() % RandomPorts));
                port = IsListening(chosen) ? (ushort)0 : chosen;
            }

            var listener = new TcpListener(address, port, arrived, isWelcome);
            _listeners.Add(listener);
            status = Status.Ok;
            return listener;
        }

        /// <summary>No more come in; those that nobody took are ended.</summary>
        public void Close(TcpListener listener)
        {
            _listeners.Remove(listener);
            while (listener.Take() is { } waiting)
                waiting.Abort();
            for (var i = 0; i < _connections.Count; i++)
            {
                if (_connections[i].Listener == listener && _connections[i].IsAnswering)
                    _connections[i].Abort();
            }

            RemoveEnded();
        }

        public void Receive(in Datagram datagram)
        {
            if (datagram.IsToMany || datagram.Source.IsUnspecified || !TcpSegment.TryRead(datagram, out var segment))
                return;
            var key = new TcpKey(segment.Destination, segment.DestinationPort, segment.Source, segment.SourcePort);
            if (_byKey.TryGetValue(key, out var connection))
            {
                if (!connection.CanBeReplaced(segment))
                {
                    connection.Receive(segment);
                    Touch(connection);
                    return;
                }

                connection.Forget();
                Remove(connection);
            }

            var listener = _listeners.Find(one => one.Takes(key.Local, key.LocalPort, key.Remote));
            if (listener == null || segment.Has(TcpFlags.Acknowledge) || !segment.Has(TcpFlags.Synchronize))
            {
                if (!segment.Has(TcpFlags.Reset) && _refusals.TrySpend())
                    _writer.Refuse(segment);
                return;
            }

            if (segment.Has(TcpFlags.Reset | TcpFlags.Finish) || !TryMakeRoom())
                return;
            // Strangers can begin as many as they like, and never go on: the oldest makes room.
            if (CountAnswering() >= MostAnswering && _connections.Find(one => one.IsAnswering) is { } oldest)
            {
                oldest.Forget();
                Remove(oldest);
            }

            Add(key, listener).Answer(segment);
        }

        public bool Failed(IpAddress source, IpAddress destination, IpFailure failure, int mtu, ReadOnlySpan<byte> data)
        {
            var key = new TcpKey(source, Be.Read16(data), destination, Be.Read16(data.Slice(2)));
            if (!_byKey.TryGetValue(key, out var connection))
                return false;
            Touch(connection);
            return connection.Failed(Be.Read32(data.Slice(TcpSegment.SequenceAt)), failure, mtu);
        }

        public void Tick()
        {
            for (var i = 0; i < _connections.Count; i++)
            {
                if (_connections[i].NextDeadline() > _state.Now)
                    continue;
                _connections[i].Tick();
                Touch(_connections[i]);
            }

            for (var i = 0; i < _touched.Count; i++)
            {
                _touched[i].Send();
                _touched[i].Tell();
            }

            _touched.Clear();
            RemoveEnded();
        }

        public ulong NextDeadline()
        {
            if (_touched.Count != 0)
                return _state.Now;
            var next = StackState.Never;
            for (var i = 0; i < _connections.Count; i++)
                next = Math.Min(next, _connections[i].NextDeadline());
            return next;
        }

        /// <summary>Something was done with it from outside.</summary>
        public void Touch(TcpConnection connection)
        {
            if (!_touched.Contains(connection))
                _touched.Add(connection);
        }

        private TcpConnection Add(TcpKey key, TcpListener? listener)
        {
            var added = new TcpConnection(_state, _ip, _writer, _chunks, _secret, key, listener);
            _byKey[key] = added;
            _connections.Add(added);
            return added;
        }

        private void Remove(TcpConnection connection)
        {
            _byKey.Remove(connection.Key);
            _connections.Remove(connection);
        }

        private void RemoveEnded()
        {
            for (var i = _connections.Count - 1; i >= 0; i--)
            {
                if (!_connections[i].IsEnded)
                    continue;
                _byKey.Remove(_connections[i].Key);
                _connections.RemoveAt(i);
            }
        }

        // One that only waits for old segments goes first.
        private bool TryMakeRoom()
        {
            if (_connections.Count < MostConnections)
                return true;
            if (_connections.Find(one => one.IsLingering) is not { } oldest)
                return false;
            oldest.Forget();
            Remove(oldest);
            return true;
        }

        private int CountAnswering()
        {
            var count = 0;
            for (var i = 0; i < _connections.Count; i++)
                count += _connections[i].IsAnswering ? 1 : 0;
            return count;
        }

        private bool IsListening(ushort port) => _listeners.Exists(one => one.Port == port);
    }
}
