#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.TimeSubsystem
{
    /// <summary>
    /// Asks time servers what time it is (#89): those that the networks name, or those that the owner set instead. No others are ever asked, as
    /// each learns this machine's address and when it is on.
    /// </summary>
    internal sealed class NetworkTime
    {
        /// <summary>The owner's servers, names or addresses with spaces between them, or <see cref="NoServers"/>; empty for those of the networks.</summary>
        public const string Setting = "time-servers";

        private const string NoServers = "none";
        private const ushort Port = 123;
        private const int MostServers = 4;
        private const ulong Second = 1_000_000_000;
        private const ulong AnswerWait = 3 * Second;
        private const ulong Between = 4 * 3600 * Second;
        private const ulong FirstRetry = 64 * Second;
        private const ulong LookAgain = 600 * Second;       // for a Network that was restarted and has forgotten who to tell
        private const ulong LookAgainSoon = 5 * Second;

        private readonly INetwork _network;
        private readonly Func<Endpoint, IUdpSocket> _open;
        private readonly IConfig? _settings;
        private readonly Notification _changed;
        private readonly Func<ulong> _clock;
        private readonly Func<ulong> _random;
        private readonly Func<ulong, ulong, bool> _take;
        private readonly List<string> _refused = new List<string>();
        private readonly byte[] _message = new byte[SntpMessage.Bytes];
        private List<string> _servers = new List<string>();
        private bool _isWatchingSettings;
        private ulong _watchAt;
        private ulong _askAt;
        private ulong _askedAt;
        private int _failures;

        /// <param name="settings">Null when there are none.</param>
        /// <param name="changed">What Network and Config signal.</param>
        /// <param name="clock">Nanoseconds since the system started.</param>
        /// <param name="random">Numbers that nobody can foresee.</param>
        /// <param name="take">Gets UTC and what the clock showed then; false when it cannot be believed.</param>
        public NetworkTime(INetwork network, Func<Endpoint, IUdpSocket> open, IConfig? settings, Notification changed, Func<ulong> clock, Func<ulong> random, Func<ulong, ulong, bool> take)
        {
            _network = network;
            _open = open;
            _settings = settings;
            _changed = changed;
            _clock = clock;
            _random = random;
            _take = take;
        }

        /// <summary>The thread.</summary>
        public void Run()
        {
            var isChanged = false;
            while (true)
            {
                var next = Work(isChanged);
                var now = _clock();
                isChanged = next > now && _changed.Wait(next - now, out _) == Status.Ok;
            }
        }

        /// <summary>Does what is due; when to come again if nothing changes before.</summary>
        /// <param name="isChanged">Something about the network or the settings is another than before.</param>
        public ulong Work(bool isChanged)
        {
            Watch();
            var servers = FindServers();
            if (!AreSame(servers, _servers))
            {
                _servers = servers;
                _failures = 0;
                _askAt = 0;
            }
            else if (isChanged && _failures != 0)
            {
                // There may be a way to them now.
                _askAt = Math.Min(_askAt, _askedAt + LookAgainSoon);
            }

            if (_servers.Count == 0)
                return _watchAt;
            if (_clock() >= _askAt)
            {
                var isKnown = AskAll();
                _failures = isKnown ? 0 : _failures + 1;
                var wait = isKnown ? Between : Math.Min(Between, FirstRetry << Math.Min(_failures - 1, 16));
                // Machines that were turned on together are not all to ask together.
                _askedAt = _clock();
                _askAt = _askedAt + wait - (_random() % (wait / 8));
            }

            return Math.Min(_askAt, _watchAt);
        }

        private void Watch()
        {
            var now = _clock();
            if (_settings != null && !_isWatchingSettings)
                _isWatchingSettings = Watch(_settings.Watch);
            if (now >= _watchAt)
                _watchAt = now + (Watch(_network.Watch) ? LookAgain : LookAgainSoon);
        }

        private bool Watch(Func<Notification, Status> watch)
        {
            var signaller = _changed.ForSignalling(out var status);
            if (status != Status.Ok)
                return false;
            status = watch(signaller);
            signaller.Close();
            return status == Status.Ok;
        }

        private List<string> FindServers()
        {
            var servers = new List<string>();
            if (_settings != null && _settings.Get(Setting, out var text) == Status.Ok && text.Length != 0)
            {
                foreach (var part in text.Split(' '))
                {
                    if (part.Length != 0 && part != NoServers && servers.Count < MostServers && !servers.Contains(part))
                        servers.Add(part);
                }

                return servers;
            }

            for (uint i = 0; servers.Count < MostServers && _network.ServerAt(ServerKind.Time, i, out _, out var high, out var low) == Status.Ok; i++)
            {
                var server = AddressText.Write(high, low);
                if (!servers.Contains(server))
                    servers.Add(server);
            }

            return servers;
        }

        private static bool AreSame(List<string> left, List<string> right)
        {
            if (left.Count != right.Count)
                return false;
            for (var i = 0; i < left.Count; i++)
            {
                if (left[i] != right[i])
                    return false;
            }

            return true;
        }

        // Until one says what can be believed.
        private bool AskAll()
        {
            foreach (var server in _servers)
            {
                if (_refused.Contains(server))
                    continue;
                if (!AddressText.TryRead(server, out var high, out var low)
                    && (NameLookup.Find(_network, server, out var result, out high, out low) != Status.Ok || result != LookupResult.Found))
                    continue;
                var answer = Ask(high, low, out var time, out var at);
                if (answer == SntpAnswer.Refused)
                    _refused.Add(server);
                else if (answer == SntpAnswer.Time && _take(time, at))
                    return true;
            }

            return false;
        }

        // Each time from another port, which a stranger would have to guess too.
        private SntpAnswer Ask(ulong high, ulong low, out ulong time, out ulong at)
        {
            time = at = 0;
            var arrived = Notification.Create(out var status);
            if (status != Status.Ok)
                return SntpAnswer.Useless;
            var signaller = arrived.ForSignalling(out status);
            var answer = SntpAnswer.Useless;
            if (status == Status.Ok)
            {
                status = _network.OpenUdp(0, 0, 0, signaller, out var endpoint, out _);
                signaller.Close();
                if (status == Status.Ok)
                {
                    var socket = _open(endpoint);
                    answer = Ask(socket, arrived, high, low, out time, out at);
                    socket.Close();
                    endpoint.Close();
                }
            }

            arrived.Close();
            return answer;
        }

        private SntpAnswer Ask(IUdpSocket socket, Notification arrived, ulong high, ulong low, out ulong time, out ulong at)
        {
            time = 0;
            var number = _random();
            SntpMessage.Write(_message, number);
            var sent = at = _clock();
            if (socket.Send(high, low, Port, _message) != Status.Ok)
                return SntpAnswer.Useless;
            while (at - sent < AnswerWait)
            {
                var status = socket.Receive(out var fromHigh, out var fromLow, out var fromPort, out var data);
                at = _clock();
                if (status == Status.WouldBlock)
                {
                    if (at - sent >= AnswerWait || arrived.Wait(AnswerWait - (at - sent), out _) != Status.Ok)
                        break;
                    continue;
                }

                if (status != Status.Ok)
                    break;
                if (fromHigh != high || fromLow != low || fromPort != Port)
                    continue;
                var answer = SntpMessage.Read(data, number, at - sent, out time);
                if (answer != SntpAnswer.NotOurs)
                    return answer;
            }

            return SntpAnswer.Useless;
        }
    }
}
