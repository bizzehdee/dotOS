#nullable enable
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Net
{
    /// <summary>
    /// What the drivers of network cards share (#87): each card has a thread that moves its frames, and one that serves its client. One signal
    /// wakes the first, from the card's interrupt and from the client's calls.
    /// </summary>
    internal abstract class NetCardDriver : IDriver
    {
        /// <summary>Of the signal: what the card's interrupt is to set.</summary>
        protected const ulong InterruptBit = 1;

        private const ulong WakeBit = 2;
        private const ulong NanosecondsPerMillisecond = 1_000_000;

        private readonly List<Attached> _cards = new List<Attached>();

        /// <summary>Finds the card and brings it up, with <see cref="InterruptBit"/> of <paramref name="signal"/> for its interrupt.</summary>
        /// <param name="irq">Null when it has none, and is polled.</param>
        protected abstract Status Open(DeviceContext device, Notification signal, out INetCard? card, out Irq? irq);

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var signal = Notification.Create(out var status);
            if (status != Status.Ok)
                return status;
            status = Open(device, signal, out var card, out var irq);
            if (status != Status.Ok || card == null)
            {
                Debug.Print("device " + device.Id + " is no card this drives: " + ((ulong)status).ToString());
                irq?.Close();
                signal.Close();
                return status == Status.Ok ? Status.NotFound : status;
            }

            var attached = new Attached(device, card, irq, signal);
            status = attached.Start(device);
            if (status == Status.Ok)
                _cards.Add(attached);
            else
                attached.Stop(false);
            return status;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise)
        {
            for (var i = _cards.Count - 1; i >= 0; i--)
            {
                if (_cards[i].Id != device.Id)
                    continue;
                _cards[i].Stop(surprise);
                _cards.RemoveAt(i);
            }

            return Status.Ok;
        }

        public Status Stop()
        {
            foreach (var card in _cards)
                card.Stop(false);
            _cards.Clear();
            return Status.Ok;
        }

        public Status Suspend() => Status.Ok;

        private sealed class Attached
        {
            private readonly INetCard _card;
            private readonly Irq? _irq;
            private readonly Notification _signal;
            private readonly NetSession _session;
            private readonly NetWorker _worker;
            private Endpoint _endpoint;
            private Thread? _thread;

            public Attached(DeviceContext device, INetCard card, Irq? irq, Notification signal)
            {
                var id = device.Id;
                Id = id;
                _card = card;
                _irq = irq;
                _signal = signal;
                _session = new NetSession(card.Address, card.Mtu, card.Offloads, () => signal.Signal(WakeBit));
                _worker = new NetWorker(card, _session, Wait, irq != null, () => Clock.MonotonicNanoseconds / NanosecondsPerMillisecond,
                    line => Debug.Print("device " + id + ": " + line));
            }

            public ulong Id { get; }

            public Status Start(DeviceContext device)
            {
                _endpoint = Endpoint.Create(out var status);
                if (status != Status.Ok)
                    return status;
                var endpoint = _endpoint;
                _thread = Thread.Start(_worker.Run);
                if (_thread == null || Thread.Start(() => IpcServer.Serve(endpoint, new NetDeviceDispatcher(_session))) == null)
                    return Status.QuotaExceeded;
                status = device.Publish(endpoint);
                if (status == Status.Ok)
                    Debug.Print("device " + Id + ": address " + AddressText(_card.Address) + ", MTU " + _card.Mtu + (_irq == null ? ", polled" : string.Empty));
                return status;
            }

            // The card must have let go of the memory before that is freed.
            public void Stop(bool surprise)
            {
                _worker.Stop();
                _signal.Signal(WakeBit);
                _thread?.Join();
                _session.Stop();
                if (_endpoint.IsValid)
                    _endpoint.Close();
                if (!surprise)
                    _card.Stop();
                _irq?.Close();
                _signal.Close();
            }

            private bool Wait(int milliseconds) => _signal.Wait((ulong)milliseconds * NanosecondsPerMillisecond, out _) is Status.Ok or Status.TimedOut;

            private static string AddressText(ulong address)
            {
                const string digits = "0123456789abcdef";
                var text = new char[17];
                for (var i = 0; i < 6; i++)
                {
                    var part = (int)(address >> (8 * i)) & 0xFF;
                    text[i * 3] = digits[part >> 4];
                    text[(i * 3) + 1] = digits[part & 0xF];
                    if (i < 5)
                        text[(i * 3) + 2] = ':';
                }

                return new string(text);
            }
        }
    }
}
