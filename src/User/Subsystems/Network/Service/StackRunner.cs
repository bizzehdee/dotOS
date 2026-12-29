#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// The stack, the lock around it, and the thread that gives it what arrives and the time (#88). Whoever calls the stack does so between
    /// <see cref="Enter"/> and <see cref="Leave"/>.
    /// </summary>
    internal sealed class StackRunner
    {
        private const ulong CardBit = 1;
        private const ulong WorkBit = 2;                    // a caller left something that is due before the thread wakes
        private const int MostCards = 16;

        /// <summary>How often the thread wakes at the least, to look whether the owners of sockets are still there.</summary>
        private const ulong SweepNanoseconds = 5 * StackState.Second;

        private readonly Notification _wake;
        private readonly Func<ulong> _clock;
        private readonly List<Card> _cards = new List<Card>();
        private Lock _lock = new Lock();
        private ulong _wakesAt;
        private ulong _changesSeen;

        /// <param name="wake">What the cards signal.</param>
        /// <param name="clock">Nanoseconds since the system started.</param>
        /// <param name="random">As <see cref="StackState"/> has it.</param>
        /// <param name="addressSecret">As <see cref="InterfaceIdentifier"/> has it.</param>
        public StackRunner(Notification wake, Func<ulong> clock, Func<ulong> random, byte[] addressSecret)
        {
            _wake = wake;
            _clock = clock;
            Stack = new NetworkStack(random, addressSecret);
        }

        public NetworkStack Stack { get; }

        /// <summary>Called with the lock held, each time the thread has worked: what waits on the stack looks whether it has come.</summary>
        public Action<ulong>? Worked { get; set; }

        /// <summary>Called with the lock held, after an interface, an address or a route came or went.</summary>
        public Action? Changed { get; set; }

        public ulong Now => _clock();

        public void Enter()
        {
            _lock.Enter();
            Stack.SetTime(_clock());
        }

        /// <summary>Sends what the stack has for the cards, and lets others in.</summary>
        public void Leave()
        {
            FlushAll();
            if (Stack.Changes != _changesSeen)
            {
                _changesSeen = Stack.Changes;
                Changed?.Invoke();
            }

            var isSooner = Stack.NextDeadline() < _wakesAt;
            _lock.Exit();
            if (isSooner)
                _wake.Signal(WorkBit);
        }

        public bool HasCard(ulong publication)
        {
            Enter();
            var found = _cards.Exists(card => card.Publication == publication);
            Leave();
            return found;
        }

        /// <summary>False when it cannot be used; then the session is still the caller's.</summary>
        public bool AddCard(string name, ulong publication, Endpoint session)
        {
            var device = new NetDeviceProxy(session);
            var signaller = _wake.ForSignalling(out var status);
            if (status != Status.Ok)
                return false;
            status = device.Open(signaller, CardBit, out var address, out var mtu, out var offloads);
            signaller.Close();
            if (status != Status.Ok)
                return false;
            Enter();
            var link = new CardLink(device, offloads, Stack.Packets, _clock);
            var added = _cards.Count == MostCards ? null : Stack.AddInterface(name, address, (int)Math.Min(mtu, int.MaxValue), link);
            if (added != null)
            {
                _cards.Add(new Card(publication, session, link, added));
                link.Provide();
                Stack.ConfigureIpv4(added, _clock());
                Stack.ConfigureIpv6(added, _clock());
            }

            Leave();
            _wake.Signal(CardBit);                          // the link may be up already
            return added != null;
        }

        public void RemoveCards(Predicate<Card> isGone)
        {
            Enter();
            for (var i = _cards.Count - 1; i >= 0; i--)
            {
                var card = _cards[i];
                if (!isGone(card))
                    continue;
                _cards.RemoveAt(i);
                Stack.RemoveInterface(card.Interface, _clock());
                card.Link.Close();
                card.Session.Close();
                Debug.Print(card.Interface.Name + " is gone");
            }

            Leave();
        }

        /// <summary>Gives back what servers gave, before the system stops.</summary>
        public void Finish()
        {
            Enter();
            Stack.ReleaseAddresses(_clock());
            Leave();
        }

        /// <summary>The thread.</summary>
        public void Run()
        {
            while (true)
            {
                var wakesAt = Work();
                var now = _clock();
                if (wakesAt > now)
                    _wake.Wait(wakesAt - now, out _);
            }
        }

        /// <summary>Does all that there is to do; when to come again if nothing wakes the thread before.</summary>
        public ulong Work()
        {
            Enter();
            var isIdle = true;
            for (var i = 0; i < _cards.Count; i++)
            {
                if (!_cards[i].Link.IsGone)
                    isIdle &= _cards[i].Link.Pull(Stack, _cards[i].Interface);
            }

            var now = _clock();
            Stack.Tick(now);
            Worked?.Invoke(now);
            var wakesAt = isIdle ? Math.Min(Stack.NextDeadline(), now + SweepNanoseconds) : 0;
            _wakesAt = wakesAt;
            Leave();
            return wakesAt;
        }

        private void FlushAll()
        {
            for (var i = 0; i < _cards.Count; i++)
                _cards[i].Link.Flush();
        }
    }
}
