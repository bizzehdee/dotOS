#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>What somebody asked for, until they have taken what came of it.</summary>
    internal sealed class Lookup : IRequest
    {
        public bool IsWaiting { get; private set; } = true;

        /// <summary>Once it is not waiting any more.</summary>
        public LookupResult Result { get; private set; }

        /// <summary>The best to try first.</summary>
        public List<IpAddress> Addresses { get; } = new List<IpAddress>();

        public List<Question> Questions { get; } = new List<Question>();

        public void End(LookupResult result)
        {
            Result = result;
            IsWaiting = false;
        }
    }

    /// <summary>
    /// Finds the addresses of names (#89), by asking the servers that the networks named (RFC 1035 §7), and remembers what they said for as long as
    /// they allow. Another network can know other names, so all is forgotten when the servers change. What is looked for is nobody's
    /// business, and is not logged.
    /// </summary>
    internal sealed class Resolver
    {
        private const int MostLookups = 64;
        private const int MostQuestions = 32;
        private const int MostKnown = 256;
        private const int Ranks = 4;

        private readonly StackState _state;
        private readonly Ip _ip;
        private readonly Udp _udp;
        private readonly Tcp _tcp;
        private readonly List<Lookup> _lookups = new List<Lookup>();
        private readonly List<Question> _asking = new List<Question>();
        private readonly List<Question> _known = new List<Question>();          // the oldest first
        private ulong _changesSeen;

        public Resolver(StackState state, Ip ip, Udp udp, Tcp tcp)
        {
            _state = state;
            _ip = ip;
            _udp = udp;
            _tcp = tcp;
        }

        /// <summary>To be ended with <see cref="End"/>.</summary>
        /// <returns>Null with <see cref="Status.InvalidArgument"/> when it is no name, or <see cref="Status.QuotaExceeded"/> when there are too many.</returns>
        public Lookup? Begin(string text, AddressKinds kinds, out Status status)
        {
            status = Status.InvalidArgument;
            if (kinds == 0 || (kinds & ~AddressKinds.Both) != 0 || !DnsName.TryNormalize(text, out var name))
                return null;
            status = Status.QuotaExceeded;
            if (_lookups.Count == MostLookups || _asking.Count > MostQuestions - 2)
                return null;
            LookForChanges();
            status = Status.Ok;
            var lookup = new Lookup();
            _lookups.Add(lookup);
            if (DnsName.IsLocal(name))
            {
                if ((kinds & AddressKinds.V6) != 0)
                    lookup.Addresses.Add(IpAddress.Loopback6);
                if ((kinds & AddressKinds.V4) != 0)
                    lookup.Addresses.Add(IpAddress.Loopback4);
                lookup.End(LookupResult.Found);
                return lookup;
            }

            if (DnsName.IsPrivate(name))
            {
                lookup.End(LookupResult.NoAddress);
                return lookup;
            }

            if ((kinds & AddressKinds.V6) != 0)
                lookup.Questions.Add(Ask(name, DnsType.V6));
            if ((kinds & AddressKinds.V4) != 0)
                lookup.Questions.Add(Ask(name, DnsType.V4));
            TryEnd(lookup);
            return lookup;
        }

        public void End(Lookup lookup) => _lookups.Remove(lookup);

        public void Tick()
        {
            LookForChanges();
            for (var i = _asking.Count - 1; i >= 0; i--)
            {
                _asking[i].Tick();
                if (!_asking[i].IsAsking)
                    Keep(i);
            }

            for (var i = 0; i < _lookups.Count; i++)
                TryEnd(_lookups[i]);
        }

        public ulong NextDeadline()
        {
            if (_changesSeen != _state.Servers.Changes)
                return _state.Now;
            var next = StackState.Never;
            for (var i = 0; i < _asking.Count; i++)
                next = Math.Min(next, _asking[i].IsAsking ? _asking[i].Deadline : _state.Now);
            return next;
        }

        private void LookForChanges()
        {
            if (_changesSeen == _state.Servers.Changes)
                return;
            _changesSeen = _state.Servers.Changes;
            _known.Clear();
            for (var i = 0; i < _asking.Count; i++)
            {
                if (_asking[i].IsAsking)
                    _asking[i].Start();
            }
        }

        // Two that want the same share the question: more of them would make an answer easier to guess.
        private Question Ask(string name, DnsType type)
        {
            _known.RemoveAll(each => each.Until <= _state.Now);
            var question = _asking.Find(each => each.Type == type && each.Name == name) ?? _known.Find(each => each.Type == type && each.Name == name);
            if (question != null)
                return question;
            question = new Question(_state, _udp, _tcp, name, type);
            question.Start();
            _asking.Add(question);
            return question;
        }

        private void Keep(int index)
        {
            var question = _asking[index];
            _asking.RemoveAt(index);
            if (question.Until <= _state.Now)
                return;
            if (_known.Count == MostKnown)
                _known.RemoveAt(0);
            _known.Add(question);
        }

        private void TryEnd(Lookup lookup)
        {
            if (!lookup.IsWaiting)
                return;
            var result = LookupResult.NoAddress;
            foreach (var question in lookup.Questions)
            {
                if (question.IsAsking)
                    return;
                if (question.Result == LookupResult.NoServer || (question.Result == LookupResult.NoAnswer && result == LookupResult.NoAddress))
                    result = question.Result;
            }

            // Those of IPv6 come first, and what cannot be reached last.
            for (var rank = 0; rank < Ranks; rank++)
            {
                foreach (var question in lookup.Questions)
                {
                    foreach (var address in question.Addresses)
                    {
                        if (RankOf(address) == rank)
                            lookup.Addresses.Add(address);
                    }
                }
            }

            lookup.End(lookup.Addresses.Count != 0 ? LookupResult.Found : result);
        }

        // As much of RFC 6724 §6 as makes a difference to who tries one after the other.
        private int RankOf(IpAddress address)
        {
            if (!_ip.TryFindSource(address, out var source) || _ip.MtuTo(address) == 0)
                return 3;
            return address.IsV4 ? 1 : IsGlobal(address) == IsGlobal(source) ? 0 : 2;
        }

        private static bool IsGlobal(IpAddress address) => address.High >> 61 == 1;
    }
}
