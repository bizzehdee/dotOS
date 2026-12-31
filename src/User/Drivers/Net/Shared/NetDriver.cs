#nullable enable
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Net
{
    /// <summary>What the drivers of network cards share (#87): each card has a thread that moves its frames, and one that serves its client.</summary>
    internal abstract class NetDriver : IDriver, IResumableDriver
    {
        private const ulong NanosecondsPerMillisecond = 1_000_000;

        private readonly List<Attached> _cards = new List<Attached>();

        /// <summary>Finds the card and brings it up. Both or none.</summary>
        protected abstract Status Open(DeviceContext device, out INetCard? card, out INetSignal? signal);

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = Open(device, out var card, out var signal);
            if (status != Status.Ok || card == null || signal == null)
            {
                Debug.Print("device " + device.Id + " is no card this drives: " + ((ulong)status).ToString());
                return status == Status.Ok ? Status.NotFound : status;
            }

            var attached = new Attached(device, card, signal);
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

        public Status Suspend()
        {
            foreach (var card in _cards)
                card.Suspend();
            return Status.Ok;
        }

        public Status Resume()
        {
            foreach (var card in _cards)
                card.Resume();
            return Status.Ok;
        }

        private sealed class Attached
        {
            private readonly INetCard _card;
            private readonly INetSignal _signal;
            private readonly NetSession _session;
            private readonly NetWorker _worker;
            private Endpoint _endpoint;
            private Thread? _thread;

            public Attached(DeviceContext device, INetCard card, INetSignal signal)
            {
                var id = device.Id;
                Id = id;
                _card = card;
                _signal = signal;
                _session = new NetSession(card.Address, card.Mtu, card.Offloads, signal.Wake);
                _worker = new NetWorker(card, _session, signal.Wait, signal.HasInterrupt, () => Clock.MonotonicNanoseconds / NanosecondsPerMillisecond,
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
                    Debug.Print("device " + Id + ": address " + AddressText(_card.Address) + ", MTU " + _card.Mtu + (_signal.HasInterrupt ? string.Empty : ", polled"));
                return status;
            }

            public void Suspend() => _worker.Suspend();

            public void Resume()
            {
                _worker.Resume();
                _signal.Wake();
            }

            // The card must have let go of the memory before that is freed.
            public void Stop(bool surprise)
            {
                _worker.Stop();
                _signal.Cancel();
                _thread?.Join();
                _session.Stop();
                if (_endpoint.IsValid)
                    _endpoint.Close();
                if (!surprise)
                    _card.Stop();
                _signal.Close();
            }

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
