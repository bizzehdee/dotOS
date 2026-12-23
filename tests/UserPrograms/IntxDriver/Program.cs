using DotKernel.Abi;
using DotKernel.Drivers;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.IntxDriver
{
    /// <summary>
    /// Serves the wired interrupt of each <c>pci-serial-2x</c> it is given (#65): the card's first 16550 is made to interrupt again
    /// and again, by turning its transmitter-empty interrupt off and on, and every one must arrive. A card that is done stays on
    /// the line, is woken by the other's interrupts and acknowledges them.
    /// </summary>
    [Driver("intx-driver", Version = "0.1.0")]
    [MatchPci(0x1B36, 0x0003)]
    [BootStart]
    [Requires(DriverResources.Mmio | DriverResources.IoPorts | DriverResources.Irq)]
    internal sealed class IntxDriver : IDriver
    {
        private const int Rounds = 200;
        private const ulong TimeoutMilliseconds = 10_000;

        private const int Cards = 2;
        private const int MostPauses = 1_000;

        private const ulong InterruptEnable = 1;
        private const ulong InterruptIdentification = 2;
        private const byte TransmitterEmpty = 0x02;
        private const byte NothingPending = 0x01;

        private static volatile int s_ready;

        private static int Main() => DriverHost.Run(new IntxDriver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = device.Configuration(out var configuration);
            RegisterBlock ports = null;
            if (status == Status.Ok)
                status = device.OpenPorts(0, out ports);
            if (status == Status.Ok)
                status = Serve(device, configuration, ports);
            if (status != Status.Ok)
                Debug.Print("device " + device.Id + " cannot be served: " + ((ulong)status).ToString());
            return status;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise) => Status.Ok;

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;

        private static Status Serve(DeviceContext device, PciConfig configuration, RegisterBlock ports)
        {
            var status = device.LineInterrupt(0, out var line);
            if (status != Status.Ok)
                return status;
            device.TryDescribe(ResourceKind.Irq, 0, out var number, out _);
            configuration.Enable(PciCommand.IoSpace);
            configuration.Disable(PciCommand.InterruptDisable);
            // The first card is done long before the second, whose interrupts then have to pass it.
            var rounds = s_ready++ == 0 ? Rounds : 2 * Rounds;
            Thread.Start(() =>
            {
                // Both at once, so that they really meet on the line.
                for (var i = 0; s_ready < Cards && i < MostPauses; i++)
                    Thread.Sleep(10);
                for (var i = 0; i < rounds; i++)
                {
                    ports.Write8(InterruptEnable, 0);
                    ports.Write8(InterruptEnable, TransmitterEmpty);
                    while (true)
                    {
                        var waited = line.Wait(TimeoutMilliseconds);
                        if (waited != Status.Ok)
                        {
                            Debug.Print("device " + device.Id + " waited in vain for interrupt " + i.ToString() + ": " + ((ulong)waited).ToString());
                            return;
                        }

                        // Reading it clears a transmitter-empty interrupt.
                        var mine = (ports.Read8(InterruptIdentification) & NothingPending) == 0;
                        line.Acknowledge();
                        if (mine)
                            break;
                    }
                }

                ports.Write8(InterruptEnable, 0);
                Debug.Print("device " + device.Id + " got " + rounds.ToString() + " interrupts on line " + number.ToString());
                for (var others = 1; line.Wait() == Status.Ok; others++)
                {
                    var none = (ports.Read8(InterruptIdentification) & NothingPending) != 0;
                    line.Acknowledge();
                    if (none && others == Rounds / 2)
                        Debug.Print("device " + device.Id + " let " + others.ToString() + " interrupts of others pass");
                }
            });
            return Status.Ok;
        }
    }
}
