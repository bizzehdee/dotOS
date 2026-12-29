#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// One question to the servers for names, and then what came of it, for as long as that may be believed. Answers are not authenticated: each
    /// attempt has a random number and a random port, which who cannot see it has to guess (RFC 5452).
    /// </summary>
    internal sealed class Question : IUdpReceiver
    {
        private const ushort ServerPort = 53;
        private const int Rounds = 3;
        private const ulong FirstWait = 2 * StackState.Second;                  // doubled with each round
        private const ulong TcpWait = 5 * StackState.Second;
        private const ulong MostTime = 20 * StackState.Second;
        private const uint MostSeconds = 24 * 3600;
        private const uint MostSecondsOfNothing = 3600;
        private const int MostLongBytes = 8192;
        private const int LengthBytes = 2;

        private readonly StackState _state;
        private readonly Udp _udp;
        private readonly Tcp _tcp;
        private readonly List<IpAddress> _servers = new List<IpAddress>();
        private readonly List<IpAddress> _addresses = new List<IpAddress>();
        private readonly byte[] _message = new byte[LengthBytes + DnsMessage.MostQuestionBytes];
        private ushort _number;
        private int _round;
        private int _server = -1;
        private int _failed;                                // servers of this round that said that they cannot
        private ulong _endsAt;
        private TcpConnection? _connection;
        private byte[]? _long;                              // what came over it; null until the question went out
        private int _longBytes;

        public Question(StackState state, Udp udp, Tcp tcp, string name, DnsType type)
        {
            _state = state;
            _udp = udp;
            _tcp = tcp;
            Name = name;
            Type = type;
        }

        public string Name { get; }

        public DnsType Type { get; }

        public bool IsAsking { get; private set; } = true;

        /// <summary>Once it is not asking any more.</summary>
        public LookupResult Result { get; private set; }

        public IReadOnlyList<IpAddress> Addresses => _addresses;

        /// <summary>How long the result counts.</summary>
        public ulong Until { get; private set; }

        /// <summary>When to go on, while it is asking.</summary>
        public ulong Deadline { get; private set; } = StackState.Never;

        /// <summary>Asks the servers that there are now, also when it had begun to ask others.</summary>
        public void Start()
        {
            Stop();
            if (_endsAt == 0)
                _endsAt = _state.Now + MostTime;
            _servers.Clear();
            foreach (var server in _state.Servers.All)
            {
                if (server.Kind == ServerKind.Names && !_servers.Contains(server.Address))
                    _servers.Add(server.Address);
            }

            _round = _failed = 0;
            _server = -1;
            if (_servers.Count == 0)
                End(LookupResult.NoServer, 0);
            else
                AskNext();
        }

        public void Tick()
        {
            if (_state.Now >= _endsAt)
                End(LookupResult.NoAnswer, 0);
            else if (_connection != null)
                GoOnOverTcp(_connection);
            if (IsAsking && _state.Now >= Deadline)
                AskNext();
        }

        public void Receive(in Datagram datagram, ushort sourcePort, ReadOnlySpan<byte> data)
        {
            if (sourcePort != ServerPort || datagram.Source != _servers[_server])
                return;
            var answer = Read(data, out var seconds);
            if (answer == DnsAnswer.CutOff)
                AskOverTcp();
            else
                Take(answer, seconds);
        }

        private DnsAnswer Read(ReadOnlySpan<byte> data, out uint seconds)
        {
            _addresses.Clear();
            return DnsMessage.Read(data, _number, Name, Type, _addresses, out seconds);
        }

        private void Take(DnsAnswer answer, uint seconds)
        {
            switch (answer)
            {
                case DnsAnswer.Addresses:
                    End(LookupResult.Found, Math.Min(seconds, MostSeconds));
                    break;
                case DnsAnswer.None:
                    End(LookupResult.NoAddress, Math.Min(seconds, MostSecondsOfNothing));
                    break;
                case DnsAnswer.Useless:
                    _failed++;
                    AskNext();
                    break;
            }
        }

        private void AskNext()
        {
            Stop();
            while (true)
            {
                if (++_server == _servers.Count)
                {
                    // When all say that they cannot, asking again at once is no use.
                    if (_failed == _servers.Count || ++_round == Rounds)
                    {
                        End(LookupResult.NoAnswer, 0);
                        return;
                    }

                    _server = _failed = 0;
                }

                var length = Write();
                ushort port = 0;
                if (_udp.Open(IpAddress.Any6, ref port, this) == Status.Ok && _udp.Send(IpAddress.Any6, port, _servers[_server], ServerPort, _message.AsSpan(LengthBytes, length)) == Status.Ok)
                {
                    Deadline = Math.Min(_endsAt, _state.Now + (FirstWait << _round));
                    return;
                }

                _udp.Close(this);
                _failed++;
            }
        }

        private int Write()
        {
            _number = (ushort)_state.Random();
            return DnsMessage.WriteQuestion(_message.AsSpan(LengthBytes), _number, Name, Type);
        }

        // RFC 7766.
        private void AskOverTcp()
        {
            Stop();
            _connection = _tcp.Connect(_servers[_server], ServerPort, out _);
            Deadline = Math.Min(_endsAt, _state.Now + TcpWait);
            if (_connection == null)
                Take(DnsAnswer.Useless, 0);
        }

        private void GoOnOverTcp(TcpConnection connection)
        {
            if (connection.IsOpening && connection.Failure == Status.Ok)
                return;
            if (_long == null)
            {
                var length = Write();
                Be.Write16(_message, length);
                connection.Write(_message.AsSpan(0, LengthBytes + length));
                _tcp.Touch(connection);
                _long = new byte[LengthBytes + MostLongBytes];
                _longBytes = 0;
            }

            _longBytes += connection.Read(_long.AsSpan(_longBytes));
            var whole = _longBytes < LengthBytes ? _long.Length : LengthBytes + Be.Read16(_long);
            if (_longBytes >= whole)
            {
                var answer = Read(_long.AsSpan(LengthBytes, whole - LengthBytes), out var seconds);
                // Nobody else is at the other end, so anything but an answer is the server's fault.
                Take(answer is DnsAnswer.Addresses or DnsAnswer.None ? answer : DnsAnswer.Useless, seconds);
            }
            else if (whole > _long.Length || connection.Failure != Status.Ok || connection.IsReceivingDone || connection.IsEnded)
            {
                Take(DnsAnswer.Useless, 0);
            }
        }

        private void End(LookupResult result, uint seconds)
        {
            Stop();
            IsAsking = false;
            if (result != LookupResult.Found)
                _addresses.Clear();
            Result = result;
            Until = _state.Now + (seconds * StackState.Second);
            Deadline = StackState.Never;
        }

        private void Stop()
        {
            _udp.Close(this);
            if (_connection == null)
                return;
            _connection.Abandon();
            _tcp.Touch(_connection);
            _connection = null;
            _long = null;
        }
    }
}
