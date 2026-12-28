#nullable enable
using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Drivers.Net
{
    /// <summary>What the drivers of PCI network cards share (#87): one signal, from the card's interrupt and from the client's calls.</summary>
    internal abstract class NetCardDriver : NetDriver
    {
        /// <summary>Of the signal: what the card's interrupt is to set.</summary>
        protected const ulong InterruptBit = 1;

        private const ulong WakeBit = 2;
        private const ulong NanosecondsPerMillisecond = 1_000_000;

        /// <summary>Finds the card and brings it up, with <see cref="InterruptBit"/> of <paramref name="signal"/> for its interrupt.</summary>
        /// <param name="irq">Null when it has none, and is polled.</param>
        protected abstract Status Open(DeviceContext device, Notification signal, out INetCard? card, out Irq? irq);

        protected override Status Open(DeviceContext device, out INetCard? card, out INetSignal? signal)
        {
            card = null;
            signal = null;
            var notification = Notification.Create(out var status);
            if (status != Status.Ok)
                return status;
            status = Open(device, notification, out card, out var irq);
            var made = new CardSignal(notification, irq);
            if (status == Status.Ok && card != null)
                signal = made;
            else
                made.Close();
            return status;
        }

        private sealed class CardSignal : INetSignal
        {
            private readonly Notification _signal;
            private readonly Irq? _irq;

            public CardSignal(Notification signal, Irq? irq)
            {
                _signal = signal;
                _irq = irq;
            }

            public bool HasInterrupt => _irq != null;

            public bool Wait(int milliseconds) => _signal.Wait((ulong)milliseconds * NanosecondsPerMillisecond, out _) is Status.Ok or Status.TimedOut;

            public void Wake() => _signal.Signal(WakeBit);

            public void Cancel() => Wake();

            public void Close()
            {
                _irq?.Close();
                _signal.Close();
            }
        }
    }
}
